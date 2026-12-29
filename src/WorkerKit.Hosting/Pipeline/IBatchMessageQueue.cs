namespace WorkerKit.Hosting.Pipeline;

/// <summary>
/// Bounded in-memory queue supporting pinned batch peek with partial acknowledgment, dead-lettering, and release.
/// </summary>
/// <typeparam name="T">Payload type.</typeparam>
public interface IBatchMessageQueue<T> : IBoundedMessageQueue<T>
{
    /// <summary>
    /// Waits for at least one item and pins up to <paramref name="maxCount"/> items at the head of the queue without removing them.
    /// </summary>
    /// <param name="maxCount">Maximum number of items to pin. Must be at least 1.</param>
    /// <returns>A pinned batch, or an empty batch with <see cref="MessageBatch{T}.IsCompleted"/> set when the queue is completed and drained.</returns>
    ValueTask<MessageBatch<T>> PeekBatchAsync(int maxCount) =>
        PeekBatchAsync(maxCount, CancellationToken.None);

    /// <summary>
    /// Waits for at least one item and pins up to <paramref name="maxCount"/> items at the head of the queue without removing them.
    /// </summary>
    /// <param name="maxCount">Maximum number of items to pin. Must be at least 1.</param>
    /// <param name="cancellationToken">Token the caller can use to cancel waiting.</param>
    /// <returns>A pinned batch, or an empty batch with <see cref="MessageBatch{T}.IsCompleted"/> set when the queue is completed and drained.</returns>
    ValueTask<MessageBatch<T>> PeekBatchAsync(int maxCount, CancellationToken cancellationToken);

    /// <summary>
    /// Waits up to <paramref name="waitTimeout"/> for at least one item and pins up to <paramref name="maxCount"/> items
    /// at the head of the queue without removing them.
    /// </summary>
    /// <param name="maxCount">Maximum number of items to pin. Must be at least 1.</param>
    /// <param name="waitTimeout">
    /// Maximum time to wait for an item to arrive. <see cref="TimeSpan.Zero"/> returns immediately when empty.
    /// Use <see cref="Timeout.InfiniteTimeSpan"/> to wait indefinitely.
    /// </param>
    /// <param name="cancellationToken">Token the caller can use to cancel waiting.</param>
    /// <returns>
    /// A pinned batch when items are available; an empty batch with <see cref="MessageBatch{T}.IsCompleted"/> set to
    /// <see langword="true"/> when the queue is completed and drained; or an empty batch with <see cref="MessageBatch{T}.IsCompleted"/>
    /// set to <see langword="false"/> when <paramref name="waitTimeout"/> expires without pinning anything.
    /// </returns>
    async ValueTask<MessageBatch<T>> PeekBatchAsync(
        int maxCount,
        TimeSpan waitTimeout,
        CancellationToken cancellationToken = default)
    {
        if (maxCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCount), "maxCount must be at least 1.");
        }

        if (waitTimeout < TimeSpan.Zero && waitTimeout != Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentOutOfRangeException(nameof(waitTimeout), "waitTimeout must be non-negative or Timeout.InfiniteTimeSpan.");
        }

        if (waitTimeout == Timeout.InfiniteTimeSpan)
        {
            return await PeekBatchAsync(maxCount, cancellationToken).ConfigureAwait(false);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(waitTimeout);
        try
        {
            return await PeekBatchAsync(maxCount, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new MessageBatch<T>([], 0, IsCompleted: false);
        }
    }

    /// <summary>
    /// Removes the first <paramref name="count"/> pinned items as completed while keeping any remaining items pinned in the active batch.
    /// Ends the active batch when all pinned items have been handled.
    /// </summary>
    /// <param name="count">Number of items from the start of the active batch to acknowledge.</param>
    /// <param name="cancellationToken">Token the caller can use to cancel the operation.</param>
    /// <returns>A value task that completes when the items have been acknowledged.</returns>
    ValueTask AcknowledgeAsync(int count, CancellationToken cancellationToken = default);

    /// <summary>
    /// Moves the first <paramref name="count"/> pinned items out of the queue into the dead-letter sink.
    /// Remaining items stay pinned if any remain, or the batch ends when all pinned items have been handled.
    /// </summary>
    /// <param name="count">Number of items from the head of the active batch to dead-letter.</param>
    /// <param name="reason">Human-readable reason why the items could not be processed.</param>
    /// <param name="cancellationToken">Token the caller can use to cancel the operation.</param>
    /// <returns>A value task that completes when the items have been sent to the dead-letter sink.</returns>
    ValueTask DeadLetterAsync(int count, string reason, CancellationToken cancellationToken = default);

    /// <summary>Unpins the active batch so its items remain at the head of the queue for redelivery.</summary>
    /// <param name="cancellationToken">Token the caller can use to cancel the operation.</param>
    /// <returns>A value task that completes when the batch is released.</returns>
    ValueTask ReleaseBatchAsync(CancellationToken cancellationToken = default);
}
