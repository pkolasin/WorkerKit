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
        CancellationToken cancellationToken = default);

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
