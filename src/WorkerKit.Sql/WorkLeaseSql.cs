namespace WorkerKit.Sql;

/// <summary>
/// Table and parameter names for a leased work queue.
/// <see cref="IWorkerKitSqlDialect.BuildClaimSql"/> claims available rows whose lease is missing or expired and increments the attempt.
/// <see cref="IWorkerKitSqlDialect.BuildClaimByIdSql"/> does that for one id.
/// <see cref="IWorkerKitSqlDialect.BuildRenewLeaseSql"/> extends a lease the caller still holds and does not increment the attempt.
/// Candidate selection aliases the queue table as <c>target</c> on every provider so <see cref="ExtraPredicate"/> can use that alias.
/// </summary>
public sealed class WorkLeaseSql
{
    /// <summary>Stores <paramref name="table"/> and the default column and parameter names.</summary>
    /// <param name="table">Queue table name. A schema prefix is <c>schema.table</c>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="table"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="table"/> is empty or white space.</exception>
    public WorkLeaseSql(string table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        Table = table;
    }

    /// <summary>Queue table the statements update.</summary>
    public string Table { get; }

    /// <summary>Primary key column.</summary>
    /// <remarks>The initializer is <c>Id</c>.</remarks>
    public string IdColumn { get; init; } = "Id";

    /// <summary>Column that says when the row may be claimed.</summary>
    /// <remarks>The initializer is <c>AvailableAt</c>.</remarks>
    public string AvailableAtColumn { get; init; } = "AvailableAt";

    /// <summary>Column that stores the lease expiry.</summary>
    /// <remarks>The initializer is <c>LeaseUntil</c>. Null or a value in the past means the row can be claimed.</remarks>
    public string LeaseUntilColumn { get; init; } = "LeaseUntil";

    /// <summary>Column incremented by claim and claim-by-id.</summary>
    /// <remarks>The initializer is <c>Attempt</c>. Renew does not change it. The column is <c>NOT NULL</c>.</remarks>
    public string AttemptColumn { get; init; } = "Attempt";

    /// <summary>Column that stores the worker holding the lease.</summary>
    /// <remarks>The initializer is <c>LeasedBy</c>.</remarks>
    public string LeasedByColumn { get; init; } = "LeasedBy";

    /// <summary>Columns returned by the statement, in order.</summary>
    /// <remarks>
    /// The initializer is <c>Id</c> and <c>Attempt</c>. Aliases keep this casing. PostgreSQL would fold an unquoted alias.
    /// When <see cref="Returning"/> is set, that list is used instead.
    /// </remarks>
    public IReadOnlyList<string> ReturningColumns { get; init; } = ["Id", "Attempt"];

    /// <summary>Returning columns with optional aliases. When set, this list replaces <see cref="ReturningColumns"/>.</summary>
    public IReadOnlyList<WorkLeaseReturningColumn>? Returning { get; init; }

    /// <summary>Name of the parameter that limits a batch claim.</summary>
    /// <remarks>The initializer is <c>Max</c>. Bind an <see cref="int"/>.</remarks>
    public string MaxParameter { get; init; } = "Max";

    /// <summary>Name of the parameter that holds the lease length in seconds.</summary>
    /// <remarks>The initializer is <c>LeaseSeconds</c>. Bind an <see cref="int"/>. Ignored when <see cref="LeaseUntilParameter"/> is set.</remarks>
    public string LeaseSecondsParameter { get; init; } = "LeaseSeconds";

    /// <summary>
    /// Optional parameter that holds the lease expiry as a bound UTC timestamp.
    /// When set, claim, claim-by-id, and renew assign this parameter instead of adding <see cref="LeaseSecondsParameter"/> to the provider clock.
    /// </summary>
    public string? LeaseUntilParameter { get; init; }

    /// <summary>Name of the parameter that identifies the worker.</summary>
    /// <remarks>The initializer is <c>Worker</c>.</remarks>
    public string WorkerParameter { get; init; } = "Worker";

    /// <summary>Name of the parameter that identifies one row for claim-by-id and renew.</summary>
    /// <remarks>The initializer is <c>Id</c>.</remarks>
    public string IdParameter { get; init; } = "Id";

    /// <summary>
    /// Optional SQL predicate appended to candidate selection in <see cref="IWorkerKitSqlDialect.BuildClaimSql"/>.
    /// Reference the queue table as <c>target</c>, for example <c>target."QueueName" = @QueueName</c>.
    /// </summary>
    public string? ExtraPredicate { get; init; }

    /// <summary>
    /// Optional extra <c>SET</c> assignments applied in claim and claim-by-id, for example <c>"Error" = NULL</c>.
    /// </summary>
    public IReadOnlyList<string>? ExtraAssignments { get; init; }

    /// <summary>
    /// Optional candidate <c>ORDER BY</c> clause without the <c>ORDER BY</c> keyword.
    /// The default is <c>AvailableAt, Id</c> qualified with <c>target</c>.
    /// </summary>
    public string? OrderBy { get; init; }

    /// <summary>Optional status column. When set, claim filters <see cref="ReadyStatusValue"/> and claim statements write <see cref="ProcessingStatusValue"/>.</summary>
    public string? StatusColumn { get; init; }

    /// <summary>
    /// Status value that means the row is ready to claim.
    /// A leading <c>@</c> binds a parameter. An integer is emitted as a numeric literal. Any other value is emitted as a string literal.
    /// </summary>
    public string? ReadyStatusValue { get; init; }

    /// <summary>
    /// Status value written when a row is claimed.
    /// A leading <c>@</c> binds a parameter. An integer is emitted as a numeric literal. Any other value is emitted as a string literal.
    /// </summary>
    public string? ProcessingStatusValue { get; init; }

    /// <summary>When true, claim treats a null <see cref="AvailableAtColumn"/> as claimable.</summary>
    public bool AvailableAtNullable { get; init; }

    /// <summary>
    /// When true, claim-by-id also reclaims a row whose lease is still held by <see cref="WorkerParameter"/>.
    /// </summary>
    public bool AllowSameWorkerReclaim { get; init; }
}
