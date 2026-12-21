namespace WorkerKit.Abstractions.Queues;

/// <summary>
/// Optional enqueue settings for <see cref="IWorkQueueWriter{T}"/>.
/// </summary>
/// <param name="PartitionKey">
/// Optional ordering key. A queue must not hand two live items with the same key to workers at once.
/// Null means the item may run beside any other item.
/// </param>
/// <param name="Delay">
/// Optional wait before the item can be claimed. Null, zero, and negative values make the item available immediately.
/// </param>
/// <param name="DeduplicationKey">
/// Optional idempotency key. When an active item with the same key already exists, enqueue returns that item's id.
/// The key can be reused after the earlier item is completed or quarantined.
/// </param>
/// <param name="Headers">
/// Optional transport, correlation, and W3C trace metadata such as <c>traceparent</c>, <c>tracestate</c>, and CloudEvents attributes.
/// </param>
public sealed record WorkItemEnqueueOptions(
    string? PartitionKey = null,
    TimeSpan? Delay = null,
    string? DeduplicationKey = null,
    IReadOnlyDictionary<string, string>? Headers = null);
