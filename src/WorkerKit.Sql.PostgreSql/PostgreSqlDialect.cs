using Npgsql;

namespace WorkerKit.Sql.PostgreSql;

/// <summary>PostgreSQL dialect. Claims use <c>FOR UPDATE SKIP LOCKED</c>. Insert-if-missing uses <c>ON CONFLICT DO NOTHING</c>.</summary>
public sealed class PostgreSqlDialect : WorkerKitSqlDialect
{
    private readonly PostgreSqlOptions _options;

    /// <summary>Creates the PostgreSQL dialect with the default <see cref="PostgreSqlOptions"/>.</summary>
    public PostgreSqlDialect()
        : this(new PostgreSqlOptions())
    {
    }

    /// <summary>Creates the PostgreSQL dialect.</summary>
    /// <param name="options">Connection defaults. A null value uses <see cref="PostgreSqlOptions"/> defaults.</param>
    public PostgreSqlDialect(PostgreSqlOptions? options)
        : base(WorkerKitSqlProvider.PostgreSql)
    {
        _options = options ?? new PostgreSqlOptions();
    }

    /// <inheritdoc />
    public override string BooleanTypeName => "boolean";

    /// <inheritdoc />
    public override bool RequiresDuplicateKeyRetry => false;

    /// <inheritdoc />
    public override string UtcNowExpression => "clock_timestamp()";

    /// <inheritdoc />
    protected override char IdentifierOpen => '"';

    /// <inheritdoc />
    protected override char IdentifierClose => '"';

    /// <inheritdoc />
    public override string ListPredicate(string column, string parameterName) =>
        ListPredicateExpression(QuoteIdentifier(column), parameterName);

    /// <inheritdoc />
    public override string ListPredicateExpression(string expression, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);
        return $"{expression.Trim()} = ANY({ParameterName(parameterName)})";
    }

    /// <inheritdoc />
    public override string NotInPredicateExpression(string expression, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);
        return $"NOT ({expression.Trim()} = ANY({ParameterName(parameterName)}))";
    }

    /// <inheritdoc />
    public override string CountExpression(string alias = "Count")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(alias);
        return $"COUNT(*)::int AS {QuoteAlias(alias)}";
    }

    /// <summary>
    /// Classifies a PostgreSQL SQLSTATE.
    /// <c>40P01</c>, <c>40001</c>, <c>23505</c>, <c>55P03</c>, and every state that starts with <c>08</c> are recognized.
    /// </summary>
    /// <param name="sqlState">Five-character SQLSTATE, or null.</param>
    /// <returns>The kind for that state, or <see cref="WorkerKitSqlErrorKind.None"/>.</returns>
    public static WorkerKitSqlErrorKind ClassifyPostgreSqlState(string? sqlState)
    {
        if (string.IsNullOrEmpty(sqlState))
        {
            return WorkerKitSqlErrorKind.None;
        }

        if (sqlState.StartsWith("08", StringComparison.Ordinal))
        {
            return WorkerKitSqlErrorKind.Connection;
        }

        return sqlState switch
        {
            "40P01" => WorkerKitSqlErrorKind.Deadlock,
            "40001" => WorkerKitSqlErrorKind.SerializationFailure,
            "23505" => WorkerKitSqlErrorKind.UniqueViolation,
            "55P03" => WorkerKitSqlErrorKind.LockTimeout,
            _ => WorkerKitSqlErrorKind.None,
        };
    }

    /// <inheritdoc />
    public override DbConnection CreateConnection(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        if (string.IsNullOrWhiteSpace(builder.Timezone) && !string.IsNullOrWhiteSpace(_options.Timezone))
        {
            builder.Timezone = _options.Timezone;
        }

        return new NpgsqlConnection(builder.ConnectionString);
    }

    /// <inheritdoc />
    public override string BuildClaimSql(WorkLeaseSql lease)
    {
        var names = ReadLeaseNames(lease);
        var until = LeaseUntilAssignment(names, $"clock_timestamp() + ({names.Seconds} * interval '1 second')");
        return $"""
            UPDATE {names.Table} AS target
            SET {names.Until} = {until},
                {names.Attempt} = target.{names.Attempt} + 1,
                {names.WorkerColumn} = {names.Worker}
                {names.StatusAssignment}
                {names.ExtraAssignments}
            WHERE target.{names.Id} IN (
                SELECT target.{names.Id}
                FROM {names.Table} AS target
                WHERE {names.AvailablePredicate}
                  AND (target.{names.Until} IS NULL OR target.{names.Until} < clock_timestamp())
                  {names.StatusFilter}
                  {names.ExtraPredicate}
                ORDER BY {names.OrderBy}
                LIMIT {names.Max}
                FOR UPDATE SKIP LOCKED
            )
            RETURNING {names.Returning};
            """;
    }

    /// <inheritdoc />
    public override string BuildClaimByIdSql(WorkLeaseSql lease)
    {
        var names = ReadLeaseNames(lease);
        var until = LeaseUntilAssignment(names, $"clock_timestamp() + ({names.Seconds} * interval '1 second')");
        return $"""
            UPDATE {names.Table} AS target
            SET {names.Until} = {until},
                {names.Attempt} = target.{names.Attempt} + 1,
                {names.WorkerColumn} = {names.Worker}
                {names.StatusAssignment}
                {names.ExtraAssignments}
            WHERE target.{names.Id} = (
                SELECT target.{names.Id}
                FROM {names.Table} AS target
                WHERE target.{names.Id} = {names.IdParameter}
                  AND {names.ClaimByIdLeasePredicate}
                FOR UPDATE SKIP LOCKED
            )
            RETURNING {names.Returning};
            """;
    }

    /// <inheritdoc />
    public override string BuildRenewLeaseSql(WorkLeaseSql lease)
    {
        var names = ReadLeaseNames(lease);
        var until = LeaseUntilAssignment(names, $"clock_timestamp() + ({names.Seconds} * interval '1 second')");
        return $"""
            UPDATE {names.Table} AS target
            SET {names.Until} = {until}
            WHERE target.{names.Id} = {names.IdParameter}
              AND target.{names.WorkerColumn} = {names.Worker}
              AND target.{names.Until} >= clock_timestamp()
            RETURNING {names.Returning};
            """;
    }

    /// <inheritdoc />
    public override string BuildSchemaLockSql() => "SELECT pg_advisory_xact_lock(@Key1, @Key2);";

    /// <inheritdoc />
    public override Task AcquireSchemaLockAsync(
        DbConnection connection,
        DbTransaction transaction,
        string schemaName,
        CancellationToken cancellationToken) =>
        AcquireSchemaLockAsync(connection, transaction, schemaName, lockTimeout: null, cancellationToken);

    /// <inheritdoc />
    public override async Task AcquireSchemaLockAsync(
        DbConnection connection,
        DbTransaction transaction,
        string schemaName,
        TimeSpan? lockTimeout,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        if (lockTimeout is null)
        {
            await ExecuteAdvisoryAsync(
                connection,
                transaction,
                schemaName,
                "SELECT pg_advisory_xact_lock(@Key1, @Key2);",
                cancellationToken).ConfigureAwait(false);
            return;
        }

        await PollAdvisoryAsync(
            connection,
            transaction,
            schemaName,
            "SELECT pg_try_advisory_xact_lock(@Key1, @Key2);",
            lockTimeout.Value,
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override async Task AcquireSchemaSessionLockAsync(
        DbConnection connection,
        string schemaName,
        TimeSpan? lockTimeout,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (lockTimeout is null)
        {
            await ExecuteAdvisoryAsync(
                connection,
                transaction: null,
                schemaName,
                "SELECT pg_advisory_lock(@Key1, @Key2);",
                cancellationToken).ConfigureAwait(false);
            return;
        }

        await PollAdvisoryAsync(
            connection,
            transaction: null,
            schemaName,
            "SELECT pg_try_advisory_lock(@Key1, @Key2);",
            lockTimeout.Value,
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override Task ReleaseSchemaSessionLockAsync(
        DbConnection connection,
        string schemaName,
        CancellationToken cancellationToken) =>
        ExecuteAdvisoryAsync(
            connection,
            transaction: null,
            schemaName,
            "SELECT pg_advisory_unlock(@Key1, @Key2);",
            cancellationToken);

    private async Task PollAdvisoryAsync(
        DbConnection connection,
        DbTransaction? transaction,
        string schemaName,
        string sql,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            var acquired = await ExecuteAdvisoryScalarAsync(connection, transaction, schemaName, sql, cancellationToken)
                .ConfigureAwait(false);
            if (acquired is true)
            {
                return;
            }

            if (DateTime.UtcNow >= deadline)
            {
                throw new InvalidOperationException("PostgreSQL schema lock timed out.");
            }

            await Task.Delay(50, cancellationToken).ConfigureAwait(false);
        }
    }

    private Task ExecuteAdvisoryAsync(
        DbConnection connection,
        DbTransaction? transaction,
        string schemaName,
        string sql,
        CancellationToken cancellationToken) =>
        ExecuteAdvisoryScalarAsync(connection, transaction, schemaName, sql, cancellationToken);

    private async Task<object?> ExecuteAdvisoryScalarAsync(
        DbConnection connection,
        DbTransaction? transaction,
        string schemaName,
        string sql,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var normalized = NormalizeSchemaName(schemaName);
        await using var command = connection.CreateCommand();
        command.Transaction = BindTransaction(transaction);
        command.CommandText = sql;
        var (key1, key2) = AdvisoryLockKey(normalized);
        var first = command.CreateParameter();
        first.ParameterName = "@Key1";
        first.Value = key1;
        var second = command.CreateParameter();
        second.ParameterName = "@Key2";
        second.Value = key2;
        command.Parameters.Add(first);
        command.Parameters.Add(second);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override string BuildEnsureSchemaVersionTableSql() => """
        CREATE TABLE IF NOT EXISTS worker_kit_schema_version (
            schema_name text NOT NULL PRIMARY KEY,
            version integer NOT NULL,
            applied_at timestamptz NOT NULL
        );
        """;

    /// <inheritdoc />
    public override string BuildUpsertSchemaVersionSql() => """
        INSERT INTO worker_kit_schema_version (schema_name, version, applied_at)
        VALUES (@SchemaName, @Version, clock_timestamp())
        ON CONFLICT (schema_name) DO UPDATE
        SET version = EXCLUDED.version,
            applied_at = EXCLUDED.applied_at;
        """;

    /// <inheritdoc />
    public override string BuildEnsureSchemaMigrationTableSql(string tableName)
    {
        var table = QuoteIdentifier(tableName);
        return $"""
            CREATE TABLE IF NOT EXISTS {table} (
                schema_name text NOT NULL,
                version integer NOT NULL,
                name text NOT NULL,
                checksum char(64) NOT NULL,
                applied_at timestamptz NOT NULL,
                PRIMARY KEY (schema_name, version)
            );
            """;
    }

    /// <inheritdoc />
    public override string BuildInsertSchemaMigrationSql(string tableName)
    {
        var table = QuoteIdentifier(tableName);
        return $"""
            INSERT INTO {table} (schema_name, version, name, checksum, applied_at)
            VALUES (@SchemaName, @Version, @Name, @Checksum, clock_timestamp());
            """;
    }

    /// <inheritdoc />
    public override string BuildSchemaMigrationTableExistsSql(string tableName) =>
        $"SELECT CASE WHEN to_regclass('{tableName.Replace("'", "''", StringComparison.Ordinal)}') IS NULL THEN 0 ELSE 1 END;";

    /// <inheritdoc />
    public override string BuildSchemaVersionTableExistsSql() =>
        "SELECT CASE WHEN to_regclass('worker_kit_schema_version') IS NULL THEN 0 ELSE 1 END;";

    /// <inheritdoc />
    protected override string FormatTemporaryColumnType(Type clrType) => PostgreSqlTypeNames.Format(clrType);

    /// <inheritdoc />
    protected override string CastId(string quotedColumn, string quotedAlias) =>
        $"{quotedColumn}::bigint AS {quotedAlias}";

    /// <inheritdoc />
    protected override WorkerKitSqlErrorKind ClassifyProviderException(Exception exception) =>
        exception is PostgresException postgres
            ? ClassifyPostgreSqlState(postgres.SqlState)
            : WorkerKitSqlErrorKind.None;

    /// <inheritdoc />
    protected override int? GetProviderErrorCode(Exception exception) => null;

    /// <inheritdoc />
    protected override string? GetProviderErrorCodeText(Exception exception) =>
        exception is PostgresException postgres && !string.IsNullOrEmpty(postgres.SqlState)
            ? postgres.SqlState
            : null;
}
