using System.Text;

namespace WorkerKit.Sql;

public abstract partial class WorkerKitSqlDialect
{
    /// <summary>Physical name of the schema version table. The value is <c>worker_kit_schema_version</c>.</summary>
    public const string SchemaVersionTableName = "worker_kit_schema_version";

    /// <inheritdoc />
    public virtual IReadOnlyList<string> SplitBatches(string script)
    {
        ArgumentNullException.ThrowIfNull(script);
        var batches = new List<string>();
        var current = new StringBuilder();
        using var reader = new StringReader(script);
        while (reader.ReadLine() is { } line)
        {
            if (line.Trim().Equals("GO", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "This provider does not use GO batch separators. Remove the GO line or send one statement.");
            }

            current.AppendLine(line);
        }

        AddBatch(batches, current);
        return batches;
    }

    /// <inheritdoc />
    public abstract string BuildSchemaLockSql();

    /// <inheritdoc />
    public abstract Task AcquireSchemaLockAsync(
        DbConnection connection,
        DbTransaction transaction,
        string schemaName,
        CancellationToken cancellationToken);

    /// <inheritdoc />
    public virtual Task AcquireSchemaLockAsync(
        DbConnection connection,
        DbTransaction transaction,
        string schemaName,
        TimeSpan? lockTimeout,
        CancellationToken cancellationToken = default) =>
        AcquireSchemaLockAsync(connection, transaction, schemaName, cancellationToken);

    /// <inheritdoc />
    public virtual Task AcquireSchemaSessionLockAsync(
        DbConnection connection,
        string schemaName,
        TimeSpan? lockTimeout,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        _ = SqlText.NormalizeSchemaName(schemaName);
        _ = lockTimeout;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public virtual Task ReleaseSchemaSessionLockAsync(
        DbConnection connection,
        string schemaName,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        _ = SqlText.NormalizeSchemaName(schemaName);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public abstract string BuildEnsureSchemaVersionTableSql();

    /// <inheritdoc />
    public virtual string BuildGetSchemaVersionSql() => """
        SELECT version
        FROM worker_kit_schema_version
        WHERE schema_name = @SchemaName;
        """;

    /// <inheritdoc />
    public abstract string BuildUpsertSchemaVersionSql();

    /// <inheritdoc />
    public abstract string BuildEnsureSchemaMigrationTableSql(string tableName);

    /// <inheritdoc />
    public virtual string BuildGetSchemaMigrationsSql(string tableName)
    {
        var table = QuoteIdentifier(tableName);
        return $"""
            SELECT version, name, checksum
            FROM {table}
            WHERE schema_name = @SchemaName
            ORDER BY version;
            """;
    }

    /// <inheritdoc />
    public abstract string BuildInsertSchemaMigrationSql(string tableName);

    /// <inheritdoc />
    public abstract string BuildSchemaMigrationTableExistsSql(string tableName);

    /// <inheritdoc />
    public abstract string BuildSchemaVersionTableExistsSql();

    /// <summary>Adds a trimmed batch when it is not empty.</summary>
    /// <param name="batches">Batch list.</param>
    /// <param name="current">Current batch text.</param>
    protected static void AddBatch(List<string> batches, StringBuilder current)
    {
        var batch = current.ToString().Trim();
        if (batch.Length > 0)
        {
            batches.Add(batch);
        }

        current.Clear();
    }
}
