using System.Text;
using Microsoft.Data.SqlClient;

namespace WorkerKit.Sql.SqlServer;

/// <summary>SQL Server dialect. Claims use <c>READPAST</c> and <c>UPDLOCK</c>. Insert-if-missing retries duplicate keys.</summary>
public sealed class SqlServerDialect : WorkerKitSqlDialect
{
    /// <summary>Creates the SQL Server dialect.</summary>
    public SqlServerDialect()
        : base(WorkerKitSqlProvider.SqlServer)
    {
    }

    /// <inheritdoc />
    public override string BooleanTypeName => "bit";

    /// <inheritdoc />
    public override bool RequiresDuplicateKeyRetry => true;

    /// <inheritdoc />
    public override string UtcNowExpression => "SYSUTCDATETIME()";

    /// <inheritdoc />
    protected override char IdentifierOpen => '[';

    /// <inheritdoc />
    protected override char IdentifierClose => ']';

    /// <inheritdoc />
    protected override bool TemporaryNameHasHashPrefix => true;

    /// <inheritdoc />
    protected override string TemporaryTableKeyword => "";

    /// <inheritdoc />
    protected override string InsertMissingLockHint => " WITH (UPDLOCK, ROWLOCK)";

    /// <inheritdoc />
    public override string ListPredicate(string column, string parameterName) =>
        ListPredicateExpression(QuoteIdentifier(column), parameterName);

    /// <inheritdoc />
    public override string ListPredicateExpression(string expression, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);
        return $"{expression.Trim()} IN {ParameterName(parameterName)}";
    }

    /// <inheritdoc />
    public override string NotInPredicateExpression(string expression, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);
        return $"{expression.Trim()} NOT IN {ParameterName(parameterName)}";
    }

    /// <inheritdoc />
    public override string CountExpression(string alias = "Count")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(alias);
        return $"CAST(COUNT_BIG(*) AS int) AS {QuoteAlias(alias)}";
    }

    /// <summary>Classifies a SQL Server error number. 1205, 1222, -2, 2601, and 2627 are recognized.</summary>
    /// <param name="number">Value of <c>SqlException.Number</c>.</param>
    /// <returns>The kind for that number, or <see cref="WorkerKitSqlErrorKind.None"/>.</returns>
    public static WorkerKitSqlErrorKind ClassifySqlServerError(int number) => number switch
    {
        1205 => WorkerKitSqlErrorKind.Deadlock,
        1222 => WorkerKitSqlErrorKind.LockTimeout,
        -2 => WorkerKitSqlErrorKind.Timeout,
        2601 or 2627 => WorkerKitSqlErrorKind.UniqueViolation,
        _ => WorkerKitSqlErrorKind.None,
    };

    /// <inheritdoc />
    public override DbConnection CreateConnection(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        return new SqlConnection(connectionString);
    }

    /// <inheritdoc />
    public override string BuildClaimSql(WorkLeaseSql lease)
    {
        var names = ReadLeaseNames(lease);
        var until = LeaseUntilAssignment(names, $"DATEADD(second, {names.Seconds}, SYSUTCDATETIME())");
        return $"""
            ;WITH claim AS (
                SELECT TOP ({names.Max}) target.{names.Id}
                FROM {names.Table} AS target WITH (READPAST, UPDLOCK, ROWLOCK)
                WHERE {names.AvailablePredicate}
                  AND (target.{names.Until} IS NULL OR target.{names.Until} < SYSUTCDATETIME())
                  {names.StatusFilter}
                  {names.ExtraPredicate}
                ORDER BY {names.OrderBy}
            )
            UPDATE target
            SET {names.Until} = {until},
                {names.Attempt} = target.{names.Attempt} + 1,
                {names.WorkerColumn} = {names.Worker}
                {names.StatusAssignment}
                {names.ExtraAssignments}
            OUTPUT {names.Returning}
            FROM {names.Table} AS target
            INNER JOIN claim ON target.{names.Id} = claim.{names.Id};
            """;
    }

    /// <inheritdoc />
    public override string BuildClaimByIdSql(WorkLeaseSql lease)
    {
        var names = ReadLeaseNames(lease);
        var until = LeaseUntilAssignment(names, $"DATEADD(second, {names.Seconds}, SYSUTCDATETIME())");
        return $"""
            UPDATE target
            SET {names.Until} = {until},
                {names.Attempt} = target.{names.Attempt} + 1,
                {names.WorkerColumn} = {names.Worker}
                {names.StatusAssignment}
                {names.ExtraAssignments}
            OUTPUT {names.Returning}
            FROM {names.Table} AS target WITH (READPAST, UPDLOCK, ROWLOCK)
            WHERE target.{names.Id} = {names.IdParameter}
              AND {names.ClaimByIdLeasePredicate};
            """;
    }

    /// <inheritdoc />
    public override string BuildRenewLeaseSql(WorkLeaseSql lease)
    {
        var names = ReadLeaseNames(lease);
        var until = LeaseUntilAssignment(names, $"DATEADD(second, {names.Seconds}, SYSUTCDATETIME())");
        return $"""
            UPDATE target
            SET {names.Until} = {until}
            OUTPUT {names.Returning}
            FROM {names.Table} AS target WITH (UPDLOCK, ROWLOCK)
            WHERE target.{names.Id} = {names.IdParameter}
              AND target.{names.WorkerColumn} = {names.Worker}
              AND target.{names.Until} >= SYSUTCDATETIME();
            """;
    }

    /// <inheritdoc />
    public override string BuildInsertIfMissingSql(InsertIfMissingSql insert) =>
        BuildSqlServerInsertIfMissingSql(insert, holdLock: false);

    /// <inheritdoc />
    public override string BuildInsertIfMissingInTransactionSql(InsertIfMissingSql insert) =>
        BuildSqlServerInsertIfMissingSql(insert, holdLock: true);

    private string BuildSqlServerInsertIfMissingSql(InsertIfMissingSql insert, bool holdLock)
    {
        ArgumentNullException.ThrowIfNull(insert);
        foreach (var key in insert.KeyColumns)
        {
            if (!insert.Columns.Contains(key, StringComparer.Ordinal))
            {
                throw new ArgumentException(
                    $"Key column '{key}' must also be one of the inserted columns.",
                    nameof(insert));
            }
        }

        var table = QuoteIdentifier(insert.Table);
        var columns = insert.Columns.Select(QuoteIdentifier).ToArray();
        var parameters = insert.Columns.Select(ParameterName).ToArray();
        var output = string.IsNullOrWhiteSpace(insert.IdColumn)
            ? ""
            : "OUTPUT " + CastId($"inserted.{QuoteIdentifier(insert.IdColumn)}", QuoteAlias(insert.IdAlias));
        if (!holdLock)
        {
            var outputClause = output.Length == 0 ? "" : output + Environment.NewLine;
            return $"""
                INSERT INTO {table} ({string.Join(", ", columns)})
                {outputClause}VALUES ({string.Join(", ", parameters)});
                """;
        }

        var match = string.Join(" AND ", insert.KeyColumns.Select(column =>
            $"{QuoteIdentifier(column)} = {ParameterName(column)}"));
        var outputLine = output.Length == 0 ? "" : output + Environment.NewLine;
        return $"""
            INSERT INTO {table} ({string.Join(", ", columns)})
            {outputLine}SELECT {string.Join(", ", parameters)}
            WHERE NOT EXISTS (
                SELECT 1
                FROM {table} WITH (UPDLOCK, HOLDLOCK)
                WHERE {match}
            );
            """;
    }

    /// <inheritdoc />
    public override string BuildBulkInsertReturningIdsSql(
        string destinationTable,
        string stageTable,
        string idColumn,
        IReadOnlyList<string> columns)
    {
        var destination = QuoteIdentifier(destinationTable);
        var stage = QuoteTemporary(stageTable);
        var columnList = ColumnList(columns);
        var selectList = string.Join(", ", columns.Select(QuoteIdentifier));
        var id = CastId($"inserted.{QuoteIdentifier(idColumn)}", QuoteAlias(idColumn));
        return $"""
            INSERT INTO {destination} ({columnList})
            OUTPUT {id}
            SELECT {selectList}
            FROM {stage};
            """;
    }

    /// <inheritdoc />
    public override string BuildBulkUpsertSql(
        string destinationTable,
        string stageTable,
        IReadOnlyList<string> columns,
        IReadOnlyList<string> keyColumns,
        bool updateMatched)
    {
        EnsureKeys(columns, keyColumns);
        var destination = QuoteIdentifier(destinationTable);
        var stage = QuoteTemporary(stageTable);
        var keyList = string.Join(", ", keyColumns.Select(QuoteIdentifier));
        var projected = string.Join(", ", columns.Select(QuoteIdentifier));
        var match = string.Join(" AND ", keyColumns.Select(column =>
        {
            var quoted = QuoteIdentifier(column);
            return $"existing.{quoted} = stage.{quoted}";
        }));
        var insertColumns = ColumnList(columns);
        var insertValues = string.Join(", ", columns.Select(column => $"stage.{QuoteIdentifier(column)}"));
        var matched = "";
        if (updateMatched)
        {
            var updates = columns
                .Where(column => !keyColumns.Contains(column, StringComparer.Ordinal))
                .Select(column =>
                {
                    var quoted = QuoteIdentifier(column);
                    return $"existing.{quoted} = stage.{quoted}";
                })
                .ToArray();
            if (updates.Length > 0)
            {
                matched = "WHEN MATCHED THEN UPDATE SET " + string.Join(", ", updates);
            }
        }

        return $"""
            MERGE {destination} WITH (HOLDLOCK) AS existing
            USING (
                SELECT {projected}
                FROM (
                    SELECT {projected},
                           ROW_NUMBER() OVER (PARTITION BY {keyList} ORDER BY {keyList}) AS wk_rn
                    FROM {stage}
                ) AS numbered
                WHERE numbered.wk_rn = 1
            ) AS stage
            ON {match}
            {matched}
            WHEN NOT MATCHED THEN INSERT ({insertColumns}) VALUES ({insertValues});
            """;
    }

    /// <inheritdoc />
    public override IReadOnlyList<string> SplitBatches(string script)
    {
        ArgumentNullException.ThrowIfNull(script);
        var batches = new List<string>();
        var current = new StringBuilder();
        using var reader = new StringReader(script);
        while (reader.ReadLine() is { } line)
        {
            if (line.Trim().Equals("GO", StringComparison.OrdinalIgnoreCase))
            {
                AddBatch(batches, current);
                continue;
            }

            current.AppendLine(line);
        }

        AddBatch(batches, current);
        return batches;
    }

    /// <inheritdoc />
    public override string BuildSchemaLockSql() => """
        DECLARE @result int;
        EXEC @result = sp_getapplock
            @Resource = @Resource,
            @LockMode = 'Exclusive',
            @LockOwner = 'Transaction',
            @LockTimeout = @LockTimeout;
        SELECT @result;
        """;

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
        await AcquireSqlServerLockAsync(
            connection,
            transaction,
            schemaName,
            lockOwner: "Transaction",
            lockTimeout,
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override Task AcquireSchemaSessionLockAsync(
        DbConnection connection,
        string schemaName,
        TimeSpan? lockTimeout,
        CancellationToken cancellationToken) =>
        AcquireSqlServerLockAsync(connection, transaction: null, schemaName, "Session", lockTimeout, cancellationToken);

    /// <inheritdoc />
    public override async Task ReleaseSchemaSessionLockAsync(
        DbConnection connection,
        string schemaName,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var normalized = NormalizeSchemaName(schemaName);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            DECLARE @result int;
            EXEC @result = sp_releaseapplock
                @Resource = @Resource,
                @LockOwner = 'Session';
            SELECT @result;
            """;
        var resource = command.CreateParameter();
        resource.ParameterName = "@Resource";
        resource.Value = "WorkerKit.Schema:" + normalized;
        command.Parameters.Add(resource);
        await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task AcquireSqlServerLockAsync(
        DbConnection connection,
        DbTransaction? transaction,
        string schemaName,
        string lockOwner,
        TimeSpan? lockTimeout,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var normalized = NormalizeSchemaName(schemaName);
        await using var command = connection.CreateCommand();
        command.Transaction = BindTransaction(transaction);
        command.CommandText = $"""
            DECLARE @result int;
            EXEC @result = sp_getapplock
                @Resource = @Resource,
                @LockMode = 'Exclusive',
                @LockOwner = '{lockOwner}',
                @LockTimeout = @LockTimeout;
            SELECT @result;
            """;
        var resource = command.CreateParameter();
        resource.ParameterName = "@Resource";
        resource.Value = "WorkerKit.Schema:" + normalized;
        command.Parameters.Add(resource);
        var timeout = command.CreateParameter();
        timeout.ParameterName = "@LockTimeout";
        timeout.Value = lockTimeout is null ? -1 : (int)Math.Clamp(lockTimeout.Value.TotalMilliseconds, 0, int.MaxValue);
        command.Parameters.Add(timeout);
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (result is int code && code < 0)
        {
            throw new InvalidOperationException($"SQL Server schema lock failed with code {code}.");
        }
    }

    /// <inheritdoc />
    public override string BuildEnsureSchemaVersionTableSql() => """
        IF OBJECT_ID(N'dbo.worker_kit_schema_version', N'U') IS NULL
        BEGIN
            CREATE TABLE dbo.worker_kit_schema_version (
                schema_name nvarchar(200) NOT NULL CONSTRAINT PK_worker_kit_schema_version PRIMARY KEY,
                version int NOT NULL,
                applied_at datetime2 NOT NULL
            );
        END
        """;

    /// <inheritdoc />
    public override string BuildUpsertSchemaVersionSql() => """
        UPDATE dbo.worker_kit_schema_version
        SET version = @Version, applied_at = SYSUTCDATETIME()
        WHERE schema_name = @SchemaName;
        IF @@ROWCOUNT = 0
        BEGIN
            INSERT INTO dbo.worker_kit_schema_version (schema_name, version, applied_at)
            VALUES (@SchemaName, @Version, SYSUTCDATETIME());
        END
        """;

    /// <inheritdoc />
    public override string BuildEnsureSchemaMigrationTableSql(string tableName)
    {
        var table = QuoteIdentifier(tableName);
        return $"""
            IF OBJECT_ID(N'{tableName.Replace("'", "''", StringComparison.Ordinal)}', N'U') IS NULL
            BEGIN
                CREATE TABLE {table} (
                    schema_name nvarchar(200) NOT NULL,
                    version int NOT NULL,
                    name nvarchar(200) NOT NULL,
                    checksum char(64) NOT NULL,
                    applied_at datetime2 NOT NULL,
                    CONSTRAINT {QuoteIdentifier("PK_" + tableName.Replace('.', '_'))} PRIMARY KEY (schema_name, version)
                );
            END
            """;
    }

    /// <inheritdoc />
    public override string BuildInsertSchemaMigrationSql(string tableName)
    {
        var table = QuoteIdentifier(tableName);
        return $"""
            INSERT INTO {table} (schema_name, version, name, checksum, applied_at)
            VALUES (@SchemaName, @Version, @Name, @Checksum, SYSUTCDATETIME());
            """;
    }

    /// <inheritdoc />
    public override string BuildSchemaMigrationTableExistsSql(string tableName) =>
        $"SELECT CASE WHEN OBJECT_ID(N'{tableName.Replace("'", "''", StringComparison.Ordinal)}', N'U') IS NULL THEN 0 ELSE 1 END;";

    /// <inheritdoc />
    public override string BuildSchemaVersionTableExistsSql() =>
        "SELECT CASE WHEN OBJECT_ID(N'dbo.worker_kit_schema_version', N'U') IS NULL THEN 0 ELSE 1 END;";

    /// <inheritdoc />
    protected override string ReturningList(IReadOnlyList<WorkLeaseReturningColumn> columns)
    {
        return string.Join(", ", columns.Select(column =>
        {
            var quoted = QuoteIdentifier(column.Column);
            return $"inserted.{quoted} AS {QuoteAlias(column.ResultName)}";
        }));
    }

    /// <inheritdoc />
    protected override string FormatTemporaryColumnType(Type clrType) => SqlServerTypeNames.Format(clrType);

    /// <inheritdoc />
    protected override string CastId(string quotedColumn, string quotedAlias) =>
        $"CAST({quotedColumn} AS bigint) AS {quotedAlias}";

    /// <inheritdoc />
    protected override WorkerKitSqlErrorKind ClassifyProviderException(Exception exception)
    {
        if (exception is not SqlException sql)
        {
            return WorkerKitSqlErrorKind.None;
        }

        var kind = ClassifySqlServerError(sql.Number);
        if (kind != WorkerKitSqlErrorKind.None)
        {
            return kind;
        }

        foreach (SqlError error in sql.Errors)
        {
            kind = ClassifySqlServerError(error.Number);
            if (kind != WorkerKitSqlErrorKind.None)
            {
                return kind;
            }
        }

        return WorkerKitSqlErrorKind.None;
    }

    /// <inheritdoc />
    protected override int? GetProviderErrorCode(Exception exception) =>
        exception is SqlException sql ? sql.Number : null;
}
