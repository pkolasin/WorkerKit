namespace WorkerKit.Hosting.Pipeline;

/// <summary>
/// A batch of items pinned at the head of an <see cref="IBatchMessageQueue{T}"/> awaiting acknowledgment or release.
/// </summary>
/// <typeparam name="T">Payload type.</typeparam>
/// <param name="Items">Pinned items in FIFO order.</param>
/// <param name="BatchId">Monotonic batch identifier assigned by the queue.</param>
/// <param name="IsCompleted"><see langword="true"/> when the queue is completed and no more items will arrive after this batch.</param>
public sealed record MessageBatch<T>(
    IReadOnlyList<T> Items,
    long BatchId,
    bool IsCompleted);
