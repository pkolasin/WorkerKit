namespace WorkerKit.Sql;

public abstract partial class WorkerKitSqlDialect
{
    /// <inheritdoc />
    public abstract string BuildClaimSql(WorkLeaseSql lease);

    /// <inheritdoc />
    public abstract string BuildClaimByIdSql(WorkLeaseSql lease);

    /// <inheritdoc />
    public abstract string BuildRenewLeaseSql(WorkLeaseSql lease);

    /// <inheritdoc />
    public virtual string BuildInsertIfMissingSql(InsertIfMissingSql insert)
    {
        ArgumentNullException.ThrowIfNull(insert);
        EnsureKeysAreColumns(insert);
        var table = QuoteIdentifier(insert.Table);
        var columns = insert.Columns.Select(QuoteIdentifier).ToArray();
        var parameters = insert.Columns.Select(SqlText.Parameter).ToArray();
        var columnList = string.Join(", ", columns);
        var valueList = string.Join(", ", parameters);
        var keys = string.Join(", ", insert.KeyColumns.Select(QuoteIdentifier));
        var returning = CastId(QuoteIdentifier(insert.IdColumn), QuoteAlias(insert.IdAlias));
        return $"""
            INSERT INTO {table} ({columnList})
            VALUES ({valueList})
            ON CONFLICT ({keys}) DO NOTHING
            RETURNING {returning};
            """;
    }

    /// <inheritdoc />
    public virtual string BuildSelectIdByKeySql(InsertIfMissingSql insert)
    {
        ArgumentNullException.ThrowIfNull(insert);
        var table = QuoteIdentifier(insert.Table);
        var id = CastId(QuoteIdentifier(insert.IdColumn), QuoteAlias(insert.IdAlias));
        var filter = string.Join(" AND ", insert.KeyColumns.Select(column =>
            $"{QuoteIdentifier(column)} = {SqlText.Parameter(column)}"));
        return $"""
            SELECT {id}
            FROM {table}
            WHERE {filter};
            """;
    }

    /// <summary>Reads quoted lease names from <paramref name="lease"/>.</summary>
    /// <param name="lease">Lease table and parameter names.</param>
    /// <returns>The quoted names.</returns>
    protected LeaseSqlNames ReadLeaseNames(WorkLeaseSql lease) => LeaseSqlNames.Read(this, lease);

    /// <summary>Quoted lease column and parameter names.</summary>
    protected sealed class LeaseSqlNames
    {
        private LeaseSqlNames(
            string table,
            string id,
            string available,
            string until,
            string attempt,
            string workerColumn,
            string returning,
            string max,
            string seconds,
            string worker,
            string idParameter)
        {
            Table = table;
            Id = id;
            Available = available;
            Until = until;
            Attempt = attempt;
            WorkerColumn = workerColumn;
            Returning = returning;
            Max = max;
            Seconds = seconds;
            Worker = worker;
            IdParameter = idParameter;
        }

        /// <summary>Quoted table.</summary>
        public string Table { get; }

        /// <summary>Quoted id column.</summary>
        public string Id { get; }

        /// <summary>Quoted available-at column.</summary>
        public string Available { get; }

        /// <summary>Quoted lease-until column.</summary>
        public string Until { get; }

        /// <summary>Quoted attempt column.</summary>
        public string Attempt { get; }

        /// <summary>Quoted leased-by column.</summary>
        public string WorkerColumn { get; }

        /// <summary>Returning list.</summary>
        public string Returning { get; }

        /// <summary>Max parameter.</summary>
        public string Max { get; }

        /// <summary>Lease seconds parameter.</summary>
        public string Seconds { get; }

        /// <summary>Worker parameter.</summary>
        public string Worker { get; }

        /// <summary>Id parameter.</summary>
        public string IdParameter { get; }

        /// <summary>Reads and quotes the names.</summary>
        /// <param name="dialect">Dialect that quotes identifiers.</param>
        /// <param name="lease">Lease names.</param>
        /// <returns>The quoted names.</returns>
        public static LeaseSqlNames Read(WorkerKitSqlDialect dialect, WorkLeaseSql lease)
        {
            ArgumentNullException.ThrowIfNull(lease);
            if (lease.ReturningColumns is null || lease.ReturningColumns.Count == 0)
            {
                throw new ArgumentException("At least one returning column is required.", nameof(lease));
            }

            return new LeaseSqlNames(
                dialect.QuoteIdentifier(lease.Table),
                dialect.QuoteIdentifier(lease.IdColumn),
                dialect.QuoteIdentifier(lease.AvailableAtColumn),
                dialect.QuoteIdentifier(lease.LeaseUntilColumn),
                dialect.QuoteIdentifier(lease.AttemptColumn),
                dialect.QuoteIdentifier(lease.LeasedByColumn),
                dialect.ReturningList(lease.ReturningColumns),
                SqlText.Parameter(lease.MaxParameter),
                SqlText.Parameter(lease.LeaseSecondsParameter),
                SqlText.Parameter(lease.WorkerParameter),
                SqlText.Parameter(lease.IdParameter));
        }
    }

    /// <summary>Builds the returning column list. The default source is <c>target</c>.</summary>
    /// <param name="columns">Returning columns.</param>
    /// <returns>The returning list.</returns>
    protected virtual string ReturningList(IReadOnlyList<string> columns)
    {
        return string.Join(", ", columns.Select(column =>
        {
            var quoted = QuoteIdentifier(column);
            return $"target.{quoted} AS {QuoteAlias(column)}";
        }));
    }

    private static void EnsureKeysAreColumns(InsertIfMissingSql insert)
    {
        foreach (var key in insert.KeyColumns)
        {
            if (!insert.Columns.Contains(key, StringComparer.Ordinal))
            {
                throw new ArgumentException(
                    $"Key column '{key}' must also be one of the inserted columns.",
                    nameof(insert));
            }
        }
    }
}
