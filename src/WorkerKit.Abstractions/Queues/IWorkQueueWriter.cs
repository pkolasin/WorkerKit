namespace WorkerKit.Abstractions.Queues;

/// <summary>
/// Writes payloads onto a work queue. Producers depend on this interface so they do not need claim, complete, or fail.
/// </summary>
/// <typeparam name="T">Payload type.</typeparam>
/// <remarks>
/// The batch method takes a list of tuples that contain <typeparamref name="T"/>, so the type parameter is invariant.
/// </remarks>
public interface IWorkQueueWriter<T>
{
    /// <summary>Appends <paramref name="payload"/> and returns the item id.</summary>
    /// <param name="payload">Body stored on the work item.</param>
    /// <param name="options">Optional partition, delay, deduplication, and headers. Null uses queue defaults.</param>
    /// <param name="cancellationToken">Token the caller can use to cancel the enqueue.</param>
    /// <returns>
    /// The new item id, or the existing active id when <see cref="WorkItemEnqueueOptions.DeduplicationKey"/> matches an item that is still pending or processing.
    /// </returns>
    Task<string> EnqueueAsync(
        T payload,
        WorkItemEnqueueOptions? options = null,
        CancellationToken cancellationToken = default);

    /// <summary>Appends every item in <paramref name="items"/> and returns the ids in the same order.</summary>
    /// <param name="items">Payloads and optional per-item settings.</param>
    /// <param name="cancellationToken">Token the caller can use to cancel the batch.</param>
    /// <returns>The item ids, one per entry in <paramref name="items"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> is null.</exception>
    Task<IReadOnlyList<string>> EnqueueBatchAsync(
        IReadOnlyList<(T Payload, WorkItemEnqueueOptions? Options)> items,
        CancellationToken cancellationToken = default);
}
