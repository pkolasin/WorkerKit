using System.Globalization;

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
        var conflict = $"""
            INSERT INTO {table} ({columnList})
            VALUES ({valueList})
            ON CONFLICT ({keys}) DO NOTHING
            """;
        if (string.IsNullOrWhiteSpace(insert.IdColumn))
        {
            return conflict + ";";
        }

        var returning = CastId(QuoteIdentifier(insert.IdColumn), QuoteAlias(insert.IdAlias));
        return conflict + $"""

            RETURNING {returning};
            """;
    }

    /// <inheritdoc />
    public virtual string BuildInsertIfMissingInTransactionSql(InsertIfMissingSql insert) =>
        BuildInsertIfMissingSql(insert);

    /// <inheritdoc />
    public virtual string BuildSelectIdByKeySql(InsertIfMissingSql insert)
    {
        ArgumentNullException.ThrowIfNull(insert);
        if (string.IsNullOrWhiteSpace(insert.IdColumn))
        {
            throw new ArgumentException("Insert-if-missing requires IdColumn to select the existing id.", nameof(insert));
        }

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
            string returningWithoutSource,
            string max,
            string seconds,
            string worker,
            string idParameter,
            string? leaseUntilParameter,
            string availablePredicate,
            string extraPredicate,
            string extraAssignments,
            string orderBy,
            string statusFilter,
            string statusAssignment,
            string claimByIdLeasePredicate)
        {
            Table = table;
            Id = id;
            Available = available;
            Until = until;
            Attempt = attempt;
            WorkerColumn = workerColumn;
            Returning = returning;
            ReturningWithoutSource = returningWithoutSource;
            Max = max;
            Seconds = seconds;
            Worker = worker;
            IdParameter = idParameter;
            LeaseUntilParameter = leaseUntilParameter;
            AvailablePredicate = availablePredicate;
            ExtraPredicate = extraPredicate;
            ExtraAssignments = extraAssignments;
            OrderBy = orderBy;
            StatusFilter = statusFilter;
            StatusAssignment = statusAssignment;
            ClaimByIdLeasePredicate = claimByIdLeasePredicate;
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

        /// <summary>Returning list without a table source, used by SQLite <c>RETURNING</c>.</summary>
        public string ReturningWithoutSource { get; }

        /// <summary>Max parameter.</summary>
        public string Max { get; }

        /// <summary>Lease seconds parameter.</summary>
        public string Seconds { get; }

        /// <summary>Worker parameter.</summary>
        public string Worker { get; }

        /// <summary>Id parameter.</summary>
        public string IdParameter { get; }

        /// <summary>Optional bound lease-until parameter.</summary>
        public string? LeaseUntilParameter { get; }

        /// <summary>Available-at predicate qualified with <c>target</c>.</summary>
        public string AvailablePredicate { get; }

        /// <summary>Optional extra predicate, including a leading <c>AND</c>, or empty.</summary>
        public string ExtraPredicate { get; }

        /// <summary>Optional extra assignments, including a leading comma, or empty.</summary>
        public string ExtraAssignments { get; }

        /// <summary>Candidate <c>ORDER BY</c> list.</summary>
        public string OrderBy { get; }

        /// <summary>Optional ready-status filter, including a leading <c>AND</c>, or empty.</summary>
        public string StatusFilter { get; }

        /// <summary>Optional processing-status assignment, including a leading comma, or empty.</summary>
        public string StatusAssignment { get; }

        /// <summary>Lease predicate for claim-by-id.</summary>
        public string ClaimByIdLeasePredicate { get; }

        /// <summary>Reads and quotes the names.</summary>
        /// <param name="dialect">Dialect that quotes identifiers.</param>
        /// <param name="lease">Lease names.</param>
        /// <returns>The quoted names.</returns>
        public static LeaseSqlNames Read(WorkerKitSqlDialect dialect, WorkLeaseSql lease)
        {
            ArgumentNullException.ThrowIfNull(lease);
            var returningColumns = ResolveReturning(lease);
            var available = dialect.QuoteIdentifier(lease.AvailableAtColumn);
            var until = dialect.QuoteIdentifier(lease.LeaseUntilColumn);
            var workerColumn = dialect.QuoteIdentifier(lease.LeasedByColumn);
            var worker = SqlText.Parameter(lease.WorkerParameter);
            var availablePredicate = lease.AvailableAtNullable
                ? $"(target.{available} IS NULL OR target.{available} <= {dialect.UtcNowExpression})"
                : $"target.{available} <= {dialect.UtcNowExpression}";
            var extraPredicate = string.IsNullOrWhiteSpace(lease.ExtraPredicate)
                ? ""
                : " AND (" + lease.ExtraPredicate.Trim() + ")";
            var extraAssignments = FormatExtraAssignments(lease.ExtraAssignments);
            var orderBy = string.IsNullOrWhiteSpace(lease.OrderBy)
                ? $"target.{available}, target.{dialect.QuoteIdentifier(lease.IdColumn)}"
                : lease.OrderBy.Trim();
            var (statusFilter, statusAssignment) = FormatStatus(dialect, lease);
            var expired = $"(target.{until} IS NULL OR target.{until} < {dialect.UtcNowExpression})";
            var claimById = lease.AllowSameWorkerReclaim
                ? $"({expired} OR target.{workerColumn} = {worker})"
                : expired;
            string? leaseUntilParameter = null;
            if (!string.IsNullOrWhiteSpace(lease.LeaseUntilParameter))
            {
                leaseUntilParameter = SqlText.Parameter(lease.LeaseUntilParameter);
            }

            return new LeaseSqlNames(
                dialect.QuoteIdentifier(lease.Table),
                dialect.QuoteIdentifier(lease.IdColumn),
                available,
                until,
                dialect.QuoteIdentifier(lease.AttemptColumn),
                workerColumn,
                dialect.ReturningList(returningColumns),
                dialect.ReturningListWithoutSource(returningColumns),
                SqlText.Parameter(lease.MaxParameter),
                SqlText.Parameter(lease.LeaseSecondsParameter),
                worker,
                SqlText.Parameter(lease.IdParameter),
                leaseUntilParameter,
                availablePredicate,
                extraPredicate,
                extraAssignments,
                orderBy,
                statusFilter,
                statusAssignment,
                claimById);
        }

        private static IReadOnlyList<WorkLeaseReturningColumn> ResolveReturning(WorkLeaseSql lease)
        {
            if (lease.Returning is { Count: > 0 })
            {
                return lease.Returning;
            }

            if (lease.ReturningColumns is null || lease.ReturningColumns.Count == 0)
            {
                throw new ArgumentException("At least one returning column is required.", nameof(lease));
            }

            return lease.ReturningColumns.Select(column => new WorkLeaseReturningColumn(column)).ToArray();
        }

        private static string FormatExtraAssignments(IReadOnlyList<string>? assignments)
        {
            if (assignments is null || assignments.Count == 0)
            {
                return "";
            }

            var parts = new List<string>(assignments.Count);
            foreach (var assignment in assignments)
            {
                if (string.IsNullOrWhiteSpace(assignment))
                {
                    throw new ArgumentException("Extra assignment must not be empty.", nameof(assignments));
                }

                parts.Add(assignment.Trim());
            }

            return ", " + string.Join(", ", parts);
        }

        private static (string Filter, string Assignment) FormatStatus(WorkerKitSqlDialect dialect, WorkLeaseSql lease)
        {
            if (string.IsNullOrWhiteSpace(lease.StatusColumn))
            {
                return ("", "");
            }

            if (string.IsNullOrWhiteSpace(lease.ReadyStatusValue) || string.IsNullOrWhiteSpace(lease.ProcessingStatusValue))
            {
                throw new ArgumentException(
                    "StatusColumn requires ReadyStatusValue and ProcessingStatusValue.",
                    nameof(lease));
            }

            var column = dialect.QuoteIdentifier(lease.StatusColumn);
            var ready = FormatStatusValue(lease.ReadyStatusValue);
            var processing = FormatStatusValue(lease.ProcessingStatusValue);
            return ($" AND target.{column} = {ready}", $", {column} = {processing}");
        }

        private static string FormatStatusValue(string value)
        {
            var trimmed = value.Trim();
            if (trimmed[0] == '@')
            {
                return SqlText.Parameter(trimmed);
            }

            if (long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            {
                return trimmed;
            }

            return "'" + trimmed.Replace("'", "''", StringComparison.Ordinal) + "'";
        }
    }

    /// <summary>Builds the returning column list. The default source is <c>target</c>.</summary>
    /// <param name="columns">Returning columns.</param>
    /// <returns>The returning list.</returns>
    protected virtual string ReturningList(IReadOnlyList<string> columns) =>
        ReturningList(columns.Select(column => new WorkLeaseReturningColumn(column)).ToArray());

    /// <summary>Builds the returning column list from aliased columns. The default source is <c>target</c>.</summary>
    /// <param name="columns">Returning columns.</param>
    /// <returns>The returning list.</returns>
    protected virtual string ReturningList(IReadOnlyList<WorkLeaseReturningColumn> columns)
    {
        return string.Join(", ", columns.Select(column =>
        {
            var quoted = QuoteIdentifier(column.Column);
            return $"target.{quoted} AS {QuoteAlias(column.ResultName)}";
        }));
    }

    /// <summary>Builds a returning list that does not qualify the source table.</summary>
    /// <param name="columns">Returning columns.</param>
    /// <returns>The returning list.</returns>
    protected virtual string ReturningListWithoutSource(IReadOnlyList<WorkLeaseReturningColumn> columns)
    {
        return string.Join(", ", columns.Select(column =>
        {
            var quoted = QuoteIdentifier(column.Column);
            return $"{quoted} AS {QuoteAlias(column.ResultName)}";
        }));
    }

    /// <summary>SQL expression assigned to the lease-until column.</summary>
    /// <param name="names">Lease names.</param>
    /// <param name="secondsExpression">Provider expression that adds <see cref="LeaseSqlNames.Seconds"/> to the clock.</param>
    /// <returns>The bound parameter or the seconds expression.</returns>
    protected static string LeaseUntilAssignment(LeaseSqlNames names, string secondsExpression) =>
        names.LeaseUntilParameter ?? secondsExpression;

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
