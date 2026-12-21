using System.Text;

namespace WorkerKit.Sql.Queues;

internal static class SqlQueueSchema
{
    public const string MigrationSchemaName = "worker_kit_queue";

    public static string QualifiedTable(SqlQueueOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.SchemaName))
        {
            return options.TableName;
        }

        return options.SchemaName.Trim() + "." + options.TableName;
    }

    public static string QualifiedHistoryTable(SqlQueueOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.SchemaName))
        {
            return options.MigrationHistoryTableName;
        }

        return options.SchemaName.Trim() + "." + options.MigrationHistoryTableName;
    }

    public static SchemaMigration CreateMigration(IWorkerKitSqlDialect dialect, SqlQueueOptions options) =>
        new(1, BuildSql(dialect, options), "create_worker_kit_queue", transactional: dialect.Provider != WorkerKitSqlProvider.SqlServer);

    public static WorkLeaseSql CreateLease(IWorkerKitSqlDialect dialect, SqlQueueOptions options)
    {
        var table = dialect.QuoteIdentifier(QualifiedTable(options));
        var queue = dialect.QuoteIdentifier("queue_name");
        var status = dialect.QuoteIdentifier("status");
        var partition = dialect.QuoteIdentifier("partition_key");
        var available = dialect.QuoteIdentifier("available_at");
        var id = dialect.QuoteIdentifier("id");
        var lease = dialect.QuoteIdentifier("lease_until");
        var earlier = dialect.QuoteAlias("earlier");
        var predicate = new StringBuilder();
        predicate.Append("target.").Append(queue).Append(" = @QueueName AND target.")
            .Append(status).Append(" IN ('pending', 'processing')");
        if (options.EnforcePartitionKeyOrdering)
        {
            predicate.Append(" AND (target.").Append(partition).Append(" IS NULL OR NOT EXISTS (SELECT 1 FROM ")
                .Append(table).Append(" AS ").Append(earlier)
                .Append(" WHERE ").Append(earlier).Append('.').Append(queue).Append(" = target.").Append(queue)
                .Append(" AND ").Append(earlier).Append('.').Append(partition).Append(" = target.").Append(partition)
                .Append(" AND ").Append(earlier).Append('.').Append(id).Append(" <> target.").Append(id)
                .Append(" AND ").Append(earlier).Append('.').Append(status).Append(" IN ('pending', 'processing')")
                .Append(" AND ((").Append(earlier).Append('.').Append(status).Append(" = 'processing' AND ")
                .Append(earlier).Append('.').Append(lease).Append(" IS NOT NULL AND ")
                .Append(earlier).Append('.').Append(lease).Append(" >= ").Append(dialect.UtcNowExpression)
                .Append(") OR (").Append(earlier).Append('.').Append(available).Append(" < target.").Append(available)
                .Append(" OR (").Append(earlier).Append('.').Append(available).Append(" = target.").Append(available)
                .Append(" AND ").Append(earlier).Append('.').Append(id).Append(" < target.").Append(id)
                .Append(")))))");
        }

        return new WorkLeaseSql(QualifiedTable(options))
        {
            IdColumn = "id",
            AvailableAtColumn = "available_at",
            LeaseUntilColumn = "lease_until",
            AttemptColumn = "attempt",
            LeasedByColumn = "leased_by",
            LeaseUntilParameter = "LeaseUntil",
            ExtraPredicate = predicate.ToString(),
            ExtraAssignments = [dialect.QuoteIdentifier("status") + " = 'processing'"],
            Returning =
            [
                new WorkLeaseReturningColumn("id"),
                new WorkLeaseReturningColumn("payload"),
                new WorkLeaseReturningColumn("headers"),
                new WorkLeaseReturningColumn("attempt"),
                new WorkLeaseReturningColumn("lease_until"),
                new WorkLeaseReturningColumn("partition_key"),
            ],
        };
    }

    public static string BuildSql(IWorkerKitSqlDialect dialect, SqlQueueOptions options)
    {
        var table = dialect.QuoteIdentifier(QualifiedTable(options));
        var rawTable = QualifiedTable(options);
        return dialect.Provider switch
        {
            WorkerKitSqlProvider.SqlServer => BuildSqlServer(dialect, table, rawTable, options),
            WorkerKitSqlProvider.PostgreSql => BuildPostgres(dialect, table, options),
            WorkerKitSqlProvider.Sqlite => BuildSqlite(dialect, table, options),
            _ => throw new ArgumentOutOfRangeException(nameof(dialect)),
        };
    }

    private static string BuildSqlite(IWorkerKitSqlDialect dialect, string table, SqlQueueOptions options)
    {
        var sql = new StringBuilder();
        sql.AppendLine("CREATE TABLE IF NOT EXISTS " + table + " (");
        sql.AppendLine("    " + dialect.QuoteIdentifier("id") + " TEXT NOT NULL PRIMARY KEY,");
        sql.AppendLine("    " + dialect.QuoteIdentifier("queue_name") + " TEXT NOT NULL,");
        sql.AppendLine("    " + dialect.QuoteIdentifier("status") + " TEXT NOT NULL,");
        sql.AppendLine("    " + dialect.QuoteIdentifier("payload") + " TEXT NOT NULL,");
        sql.AppendLine("    " + dialect.QuoteIdentifier("headers") + " TEXT NULL,");
        sql.AppendLine("    " + dialect.QuoteIdentifier("partition_key") + " TEXT NULL,");
        sql.AppendLine("    " + dialect.QuoteIdentifier("deduplication_key") + " TEXT NULL,");
        sql.AppendLine("    " + dialect.QuoteIdentifier("attempt") + " INTEGER NOT NULL,");
        sql.AppendLine("    " + dialect.QuoteIdentifier("available_at") + " TEXT NOT NULL,");
        sql.AppendLine("    " + dialect.QuoteIdentifier("lease_until") + " TEXT NULL,");
        sql.AppendLine("    " + dialect.QuoteIdentifier("leased_by") + " TEXT NULL,");
        sql.AppendLine("    " + dialect.QuoteIdentifier("created_at") + " TEXT NOT NULL,");
        sql.AppendLine("    " + dialect.QuoteIdentifier("completed_at") + " TEXT NULL,");
        sql.AppendLine("    " + dialect.QuoteIdentifier("failed_at") + " TEXT NULL,");
        sql.AppendLine("    " + dialect.QuoteIdentifier("failure_reason") + " TEXT NULL");
        sql.AppendLine(");");
        AppendSharedIndexes(sql, dialect, table, options, ifNotExists: true);
        return sql.ToString();
    }

    private static string BuildPostgres(IWorkerKitSqlDialect dialect, string table, SqlQueueOptions options)
    {
        var sql = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(options.SchemaName))
        {
            sql.AppendLine("CREATE SCHEMA IF NOT EXISTS " + dialect.QuoteIdentifier(options.SchemaName.Trim()) + ";");
        }

        sql.AppendLine("CREATE TABLE IF NOT EXISTS " + table + " (");
        sql.AppendLine("    " + dialect.QuoteIdentifier("id") + " TEXT NOT NULL PRIMARY KEY,");
        sql.AppendLine("    " + dialect.QuoteIdentifier("queue_name") + " TEXT NOT NULL,");
        sql.AppendLine("    " + dialect.QuoteIdentifier("status") + " TEXT NOT NULL,");
        sql.AppendLine("    " + dialect.QuoteIdentifier("payload") + " TEXT NOT NULL,");
        sql.AppendLine("    " + dialect.QuoteIdentifier("headers") + " TEXT NULL,");
        sql.AppendLine("    " + dialect.QuoteIdentifier("partition_key") + " TEXT NULL,");
        sql.AppendLine("    " + dialect.QuoteIdentifier("deduplication_key") + " TEXT NULL,");
        sql.AppendLine("    " + dialect.QuoteIdentifier("attempt") + " INTEGER NOT NULL,");
        sql.AppendLine("    " + dialect.QuoteIdentifier("available_at") + " TIMESTAMPTZ NOT NULL,");
        sql.AppendLine("    " + dialect.QuoteIdentifier("lease_until") + " TIMESTAMPTZ NULL,");
        sql.AppendLine("    " + dialect.QuoteIdentifier("leased_by") + " TEXT NULL,");
        sql.AppendLine("    " + dialect.QuoteIdentifier("created_at") + " TIMESTAMPTZ NOT NULL,");
        sql.AppendLine("    " + dialect.QuoteIdentifier("completed_at") + " TIMESTAMPTZ NULL,");
        sql.AppendLine("    " + dialect.QuoteIdentifier("failed_at") + " TIMESTAMPTZ NULL,");
        sql.AppendLine("    " + dialect.QuoteIdentifier("failure_reason") + " TEXT NULL");
        sql.AppendLine(");");
        AppendSharedIndexes(sql, dialect, table, options, ifNotExists: true);
        return sql.ToString();
    }

    private static string BuildSqlServer(
        IWorkerKitSqlDialect dialect,
        string table,
        string rawTable,
        SqlQueueOptions options)
    {
        var objectName = rawTable.Contains('.', StringComparison.Ordinal) ? rawTable : "dbo." + rawTable;
        var sql = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(options.SchemaName))
        {
            var schema = options.SchemaName.Trim();
            sql.AppendLine("IF NOT EXISTS (SELECT 1 FROM sys.schemas WHERE name = N'" + schema.Replace("'", "''", StringComparison.Ordinal) + "')");
            sql.AppendLine("    EXEC(N'CREATE SCHEMA " + dialect.QuoteIdentifier(schema) + "');");
            sql.AppendLine("GO");
        }

        sql.AppendLine("IF OBJECT_ID(N'" + objectName.Replace("'", "''", StringComparison.Ordinal) + "', N'U') IS NULL");
        sql.AppendLine("BEGIN");
        sql.AppendLine("    CREATE TABLE " + table + " (");
        sql.AppendLine("        " + dialect.QuoteIdentifier("id") + " NVARCHAR(64) NOT NULL CONSTRAINT " + dialect.QuoteIdentifier("PK_" + options.TableName) + " PRIMARY KEY,");
        sql.AppendLine("        " + dialect.QuoteIdentifier("queue_name") + " NVARCHAR(200) NOT NULL,");
        sql.AppendLine("        " + dialect.QuoteIdentifier("status") + " NVARCHAR(32) NOT NULL,");
        sql.AppendLine("        " + dialect.QuoteIdentifier("payload") + " NVARCHAR(MAX) NOT NULL,");
        sql.AppendLine("        " + dialect.QuoteIdentifier("headers") + " NVARCHAR(MAX) NULL,");
        sql.AppendLine("        " + dialect.QuoteIdentifier("partition_key") + " NVARCHAR(400) NULL,");
        sql.AppendLine("        " + dialect.QuoteIdentifier("deduplication_key") + " NVARCHAR(400) NULL,");
        sql.AppendLine("        " + dialect.QuoteIdentifier("attempt") + " INT NOT NULL,");
        sql.AppendLine("        " + dialect.QuoteIdentifier("available_at") + " DATETIME2 NOT NULL,");
        sql.AppendLine("        " + dialect.QuoteIdentifier("lease_until") + " DATETIME2 NULL,");
        sql.AppendLine("        " + dialect.QuoteIdentifier("leased_by") + " NVARCHAR(400) NULL,");
        sql.AppendLine("        " + dialect.QuoteIdentifier("created_at") + " DATETIME2 NOT NULL,");
        sql.AppendLine("        " + dialect.QuoteIdentifier("completed_at") + " DATETIME2 NULL,");
        sql.AppendLine("        " + dialect.QuoteIdentifier("failed_at") + " DATETIME2 NULL,");
        sql.AppendLine("        " + dialect.QuoteIdentifier("failure_reason") + " NVARCHAR(MAX) NULL");
        sql.AppendLine("    );");
        sql.AppendLine("END");
        sql.AppendLine("GO");
        AppendSharedIndexes(sql, dialect, table, options, ifNotExists: false, sqlServerObject: objectName);
        return sql.ToString();
    }

    private static void AppendSharedIndexes(
        StringBuilder sql,
        IWorkerKitSqlDialect dialect,
        string table,
        SqlQueueOptions options,
        bool ifNotExists,
        string? sqlServerObject = null)
    {
        var prefix = options.TableName;
        AppendIndex(sql, dialect, table, "IX_" + prefix + "_claim", ["queue_name", "status", "available_at", "id"], unique: false, filter: null, ifNotExists, sqlServerObject);
        AppendIndex(
            sql,
            dialect,
            table,
            "IX_" + prefix + "_partition",
            ["queue_name", "partition_key", "status", "available_at", "id"],
            unique: false,
            filter: dialect.QuoteIdentifier("partition_key") + " IS NOT NULL",
            ifNotExists,
            sqlServerObject);
        AppendIndex(
            sql,
            dialect,
            table,
            "UX_" + prefix + "_dedup",
            ["queue_name", "deduplication_key"],
            unique: true,
            filter: dialect.QuoteIdentifier("deduplication_key") + " IS NOT NULL AND " + dialect.QuoteIdentifier("status") + " IN ('pending', 'processing')",
            ifNotExists,
            sqlServerObject);
        AppendIndex(sql, dialect, table, "IX_" + prefix + "_failed", ["queue_name", "status", "failed_at"], unique: false, filter: null, ifNotExists, sqlServerObject);
        AppendIndex(sql, dialect, table, "IX_" + prefix + "_completed", ["queue_name", "status", "completed_at"], unique: false, filter: null, ifNotExists, sqlServerObject);
    }

    private static void AppendIndex(
        StringBuilder sql,
        IWorkerKitSqlDialect dialect,
        string table,
        string indexName,
        IReadOnlyList<string> columns,
        bool unique,
        string? filter,
        bool ifNotExists,
        string? sqlServerObject)
    {
        var quotedIndex = dialect.QuoteIdentifier(indexName);
        var columnList = string.Join(", ", columns.Select(dialect.QuoteIdentifier));
        var uniqueSql = unique ? "UNIQUE " : "";
        var filterSql = filter is null ? "" : " WHERE " + filter;
        if (sqlServerObject is not null)
        {
            sql.AppendLine(
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'" + indexName.Replace("'", "''", StringComparison.Ordinal)
                + "' AND object_id = OBJECT_ID(N'" + sqlServerObject.Replace("'", "''", StringComparison.Ordinal) + "'))");
            sql.AppendLine("    CREATE " + uniqueSql + "INDEX " + quotedIndex + " ON " + table + " (" + columnList + ")" + filterSql + ";");
            sql.AppendLine("GO");
            return;
        }

        var exists = ifNotExists ? "IF NOT EXISTS " : "";
        sql.AppendLine("CREATE " + uniqueSql + "INDEX " + exists + quotedIndex + " ON " + table + " (" + columnList + ")" + filterSql + ";");
    }
}
