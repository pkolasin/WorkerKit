using Microsoft.Data.Sqlite;

namespace WorkerKit.Sql.Sqlite;

/// <summary>
/// SQLite dialect for local-disk, single-node, and edge connectors.
/// SQLite is single-writer. Claims use <c>UPDATE ... WHERE Id IN (SELECT ... LIMIT @Max) RETURNING</c>.
/// Insert-if-missing uses <c>ON CONFLICT DO NOTHING RETURNING</c>.
/// </summary>
public sealed class SqliteDialect : WorkerKitSqlDialect
{
    private readonly SqliteOptions _options;
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    /// <summary>Creates the SQLite dialect with the default <see cref="SqliteOptions"/>.</summary>
    public SqliteDialect()
        : this(new SqliteOptions())
    {
    }

    /// <summary>Creates the SQLite dialect.</summary>
    /// <param name="options">Edge defaults. A null value uses <see cref="SqliteOptions"/> defaults.</param>
    public SqliteDialect(SqliteOptions? options)
        : base(WorkerKitSqlProvider.Sqlite)
    {
        _options = options ?? new SqliteOptions();
    }

    /// <inheritdoc />
    public override string BooleanTypeName => "integer";

    /// <inheritdoc />
    public override bool RequiresDuplicateKeyRetry => false;

    /// <inheritdoc />
    public override string UtcNowExpression => "strftime('%Y-%m-%d %H:%M:%f', 'now')";

    /// <inheritdoc />
    protected override char IdentifierOpen => '"';

    /// <inheritdoc />
    protected override char IdentifierClose => '"';

    /// <inheritdoc />
    public override string ListPredicate(string column, string parameterName) =>
        $"{QuoteIdentifier(column)} IN (SELECT value FROM json_each({ParameterName(parameterName)}))";

    /// <inheritdoc />
    public override string CountExpression(string alias = "Count")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(alias);
        return $"CAST(COUNT(*) AS integer) AS {QuoteAlias(alias)}";
    }

    /// <summary>
    /// Classifies a SQLite result code.
    /// <c>5</c> (BUSY) and <c>6</c> (LOCKED) are lock timeouts.
    /// <c>19</c>, <c>2067</c>, and <c>1555</c> are unique violations.
    /// </summary>
    /// <param name="code">Value of <c>SqliteException.SqliteErrorCode</c> or the extended error code.</param>
    /// <returns>The kind for that code, or <see cref="WorkerKitSqlErrorKind.None"/>.</returns>
    public static WorkerKitSqlErrorKind ClassifySqliteError(int code) => code switch
    {
        5 or 6 => WorkerKitSqlErrorKind.LockTimeout,
        19 or 2067 or 1555 => WorkerKitSqlErrorKind.UniqueViolation,
        _ => WorkerKitSqlErrorKind.None,
    };

    /// <inheritdoc />
    public override DbConnection CreateConnection(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        var builder = new SqliteConnectionStringBuilder(connectionString)
        {
            Pooling = true,
        };
        return new SqliteConnection(builder.ConnectionString);
    }

    /// <inheritdoc />
    public override async Task PrepareConnectionAsync(DbConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (_options.EnableWal)
        {
            await ExecutePragmaAsync(connection, "PRAGMA journal_mode = WAL;", cancellationToken).ConfigureAwait(false);
        }

        if (!string.IsNullOrWhiteSpace(_options.SynchronousMode))
        {
            await ExecutePragmaAsync(
                connection,
                "PRAGMA synchronous = " + _options.SynchronousMode + ";",
                cancellationToken).ConfigureAwait(false);
        }

        await ExecutePragmaAsync(
            connection,
            "PRAGMA busy_timeout = " + _options.BusyTimeoutMs + ";",
            cancellationToken).ConfigureAwait(false);

        if (_options.ForeignKeys)
        {
            await ExecutePragmaAsync(connection, "PRAGMA foreign_keys = ON;", cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public override async Task<DbTransaction> BeginWriteTransactionAsync(
        DbConnection connection,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (connection is not SqliteConnection sqlite)
        {
            throw new InvalidOperationException("SqliteDialect requires an open SqliteConnection.");
        }

        var gated = _options.SerializeInProcessWrites;
        if (gated)
        {
            await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            var inner = sqlite.BeginTransaction(deferred: false);
            return gated ? new SqliteWriteTransaction(inner, _writeGate) : inner;
        }
        catch
        {
            if (gated)
            {
                _writeGate.Release();
            }

            throw;
        }
    }

    /// <inheritdoc />
    public override DbTransaction? BindTransaction(DbTransaction? transaction) =>
        transaction is SqliteWriteTransaction gated ? gated.Inner : transaction;

    /// <inheritdoc />
    public override string BuildClaimSql(WorkLeaseSql lease)
    {
        var names = ReadLeaseNames(lease);
        return $"""
            UPDATE {names.Table}
            SET {names.Until} = strftime('%Y-%m-%d %H:%M:%f', 'now', '+' || {names.Seconds} || ' seconds'),
                {names.Attempt} = {names.Attempt} + 1,
                {names.WorkerColumn} = {names.Worker}
            WHERE {names.Id} IN (
                SELECT candidate.{names.Id}
                FROM {names.Table} AS candidate
                WHERE candidate.{names.Available} <= {UtcNowExpression}
                  AND (candidate.{names.Until} IS NULL OR candidate.{names.Until} < {UtcNowExpression})
                ORDER BY candidate.{names.Available}, candidate.{names.Id}
                LIMIT {names.Max}
            )
            RETURNING {ReturningWithoutSource(lease.ReturningColumns)};
            """;
    }

    /// <inheritdoc />
    public override string BuildClaimByIdSql(WorkLeaseSql lease)
    {
        var names = ReadLeaseNames(lease);
        return $"""
            UPDATE {names.Table}
            SET {names.Until} = strftime('%Y-%m-%d %H:%M:%f', 'now', '+' || {names.Seconds} || ' seconds'),
                {names.Attempt} = {names.Attempt} + 1,
                {names.WorkerColumn} = {names.Worker}
            WHERE {names.Id} = {names.IdParameter}
              AND ({names.Until} IS NULL OR {names.Until} < {UtcNowExpression})
            RETURNING {ReturningWithoutSource(lease.ReturningColumns)};
            """;
    }

    /// <inheritdoc />
    public override string BuildRenewLeaseSql(WorkLeaseSql lease)
    {
        var names = ReadLeaseNames(lease);
        return $"""
            UPDATE {names.Table}
            SET {names.Until} = strftime('%Y-%m-%d %H:%M:%f', 'now', '+' || {names.Seconds} || ' seconds')
            WHERE {names.Id} = {names.IdParameter}
              AND {names.WorkerColumn} = {names.Worker}
              AND {names.Until} >= {UtcNowExpression}
            RETURNING {ReturningWithoutSource(lease.ReturningColumns)};
            """;
    }

    /// <inheritdoc />
    public override string BuildSchemaLockSql() => "SELECT 1;";

    /// <inheritdoc />
    public override Task AcquireSchemaLockAsync(
        DbConnection connection,
        DbTransaction transaction,
        string schemaName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        _ = NormalizeSchemaName(schemaName);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override string BuildEnsureSchemaVersionTableSql() => """
        CREATE TABLE IF NOT EXISTS worker_kit_schema_version (
            schema_name TEXT NOT NULL PRIMARY KEY,
            version INTEGER NOT NULL,
            applied_at TEXT NOT NULL
        );
        """;

    /// <inheritdoc />
    public override string BuildUpsertSchemaVersionSql() => $"""
        INSERT INTO worker_kit_schema_version (schema_name, version, applied_at)
        VALUES (@SchemaName, @Version, {UtcNowExpression})
        ON CONFLICT (schema_name) DO UPDATE
        SET version = excluded.version,
            applied_at = excluded.applied_at;
        """;

    /// <inheritdoc />
    protected override string FormatTemporaryColumnType(Type clrType) => SqliteTypeNames.Format(clrType);

    /// <inheritdoc />
    protected override string CastId(string quotedColumn, string quotedAlias) =>
        $"CAST({quotedColumn} AS integer) AS {quotedAlias}";

    /// <inheritdoc />
    protected override WorkerKitSqlErrorKind ClassifyProviderException(Exception exception)
    {
        if (exception is not SqliteException sqlite)
        {
            return WorkerKitSqlErrorKind.None;
        }

        var kind = ClassifySqliteError(sqlite.SqliteExtendedErrorCode);
        return kind != WorkerKitSqlErrorKind.None ? kind : ClassifySqliteError(sqlite.SqliteErrorCode);
    }

    /// <inheritdoc />
    protected override int? GetProviderErrorCode(Exception exception) =>
        exception is SqliteException sqlite ? sqlite.SqliteErrorCode : null;

    private string ReturningWithoutSource(IReadOnlyList<string> columns) =>
        string.Join(", ", columns.Select(column =>
        {
            var quoted = QuoteIdentifier(column);
            return $"{quoted} AS {QuoteAlias(column)}";
        }));

    private static async Task ExecutePragmaAsync(DbConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
