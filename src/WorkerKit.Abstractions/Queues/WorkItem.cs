namespace WorkerKit.Abstractions.Queues;

/// <summary>
/// One leased unit of work. <see cref="Attempt"/> is the 1-based processing attempt: a claim increases it, and returning the item unprocessed gives that attempt back.
/// <see cref="LeaseUntil"/> is the instant the lease ends. After that instant another worker may claim the same item.
/// </summary>
/// <param name="Id">Stable id inside the queue.</param>
/// <param name="Payload">Connector-specific body. Handlers must treat it as idempotent.</param>
/// <param name="Attempt">1-based processing attempt, including this claim. It can repeat after the item is returned unprocessed.</param>
/// <param name="LeaseUntil">Exclusive end of this claim. Complete, release, or fail before another worker can reclaim.</param>
/// <param name="PartitionKey">
/// Optional ordering key, for example a customer id. A queue must not hand two live items with the same key to workers at once.
/// Null means the item may run beside any other item.
/// </param>
/// <param name="Headers">
/// Optional transport, correlation, and W3C trace metadata such as <c>traceparent</c>, <c>tracestate</c>, and CloudEvents attributes.
/// Null means the item has no headers.
/// </param>
/// <typeparam name="T">Type of <see cref="Payload"/>.</typeparam>
public sealed record WorkItem<T>(
    string Id,
    T Payload,
    int Attempt,
    DateTimeOffset LeaseUntil,
    string? PartitionKey = null,
    IReadOnlyDictionary<string, string>? Headers = null)
{
    /// <summary>Deconstructs the original five fields. <see cref="Headers"/> is omitted.</summary>
    /// <param name="Id">Stable id inside the queue.</param>
    /// <param name="Payload">Connector-specific body.</param>
    /// <param name="Attempt">1-based processing attempt, including this claim. It can repeat after the item is returned unprocessed.</param>
    /// <param name="LeaseUntil">Exclusive end of this claim.</param>
    /// <param name="PartitionKey">Optional ordering key, or null.</param>
    public void Deconstruct(
        out string Id,
        out T Payload,
        out int Attempt,
        out DateTimeOffset LeaseUntil,
        out string? PartitionKey)
    {
        Id = this.Id;
        Payload = this.Payload;
        Attempt = this.Attempt;
        LeaseUntil = this.LeaseUntil;
        PartitionKey = this.PartitionKey;
    }

    /// <summary>
    /// Identifies the lease that a claim gave this item, or <see langword="null"/> when the queue does not use lease ids.
    /// Queues that issue lease ids accept complete, release, fail, and renew calls only when this value still matches the current lease.
    /// </summary>
    /// <remarks>
    /// This property is not part of the positional constructor or of <see cref="Deconstruct(out string, out T, out int, out DateTimeOffset, out string?)"/>.
    /// Copy the item with <c>with</c> so the lease id is kept.
    /// </remarks>
    public string? LeaseId { get; init; }
}
