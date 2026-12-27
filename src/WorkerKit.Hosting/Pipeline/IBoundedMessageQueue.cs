using System.Diagnostics.CodeAnalysis;
using WorkerKit.Abstractions.Pipeline;

namespace WorkerKit.Hosting.Pipeline;

/// <summary>
/// Bounded in-memory FIFO message queue with configurable backpressure and completion semantics.
/// </summary>
/// <typeparam name="T">Payload type.</typeparam>
public interface IBoundedMessageQueue<T>
{
    /// <summary>Logical queue name.</summary>
    string Name { get; }

    /// <summary>Current number of items in the queue (including any pinned batch items).</summary>
    int Count { get; }

    /// <summary>Maximum number of items the queue can hold.</summary>
    int Capacity { get; }

    /// <summary>Total number of items accepted into the queue.</summary>
    long EnqueuedCount { get; }

    /// <summary>Total number of items dropped due to capacity limits.</summary>
    long DroppedCount { get; }

    /// <summary>Total number of items dequeued or acknowledged as completed.</summary>
    long CompletedCount { get; }

    /// <summary>Total number of items moved to the dead-letter sink.</summary>
    long DeadLetteredCount { get; }

    /// <summary>Returns <see langword="true"/> after <see cref="Complete"/> has been called.</summary>
    bool IsCompleted { get; }

    /// <summary>Enqueues an item according to the configured <see cref="BoundedQueueFullMode"/>.</summary>
    /// <param name="item">Item to enqueue.</param>
    /// <param name="cancellationToken">Token the caller can use to cancel waiting for capacity.</param>
    /// <returns>The enqueue outcome.</returns>
    ValueTask<MessageEnqueueResult> EnqueueAsync(T item, CancellationToken cancellationToken = default);

    /// <summary>Attempts to enqueue an item immediately without blocking.</summary>
    /// <param name="item">Item to enqueue.</param>
    /// <returns>The enqueue outcome.</returns>
    MessageEnqueueResult TryEnqueue(T item);

    /// <summary>Dequeues the next item, waiting asynchronously until one is available.</summary>
    /// <param name="cancellationToken">Token the caller can use to cancel waiting.</param>
    /// <returns>The dequeued item.</returns>
    ValueTask<T> DequeueAsync(CancellationToken cancellationToken = default);

    /// <summary>Attempts to dequeue the next item immediately without waiting.</summary>
    /// <param name="item">The dequeued item when successful.</param>
    /// <returns><see langword="true"/> when an item was dequeued; otherwise <see langword="false"/>.</returns>
    bool TryDequeue([MaybeNullWhen(false)] out T item);

    /// <summary>Marks the queue as complete so no further items are accepted and consumers finish after draining.</summary>
    void Complete();

    /// <summary>Reads all items from the queue until it is completed and drained.</summary>
    /// <param name="cancellationToken">Token the caller can use to cancel reading.</param>
    /// <returns>An asynchronous stream of items.</returns>
    IAsyncEnumerable<T> ReadAllAsync(CancellationToken cancellationToken = default);
}
