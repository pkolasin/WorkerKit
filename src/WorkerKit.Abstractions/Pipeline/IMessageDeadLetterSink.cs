namespace WorkerKit.Abstractions.Pipeline;

/// <summary>
/// Receives items that were dead-lettered from a bounded in-memory message queue.
/// </summary>
/// <typeparam name="T">Payload type.</typeparam>
public interface IMessageDeadLetterSink<T>
{
    /// <summary>Records a dead-lettered entry.</summary>
    /// <param name="entry">Dead-letter entry containing the queue name, item, reason, and timestamp.</param>
    /// <param name="cancellationToken">Token the caller can use to cancel the operation.</param>
    /// <returns>A value task that completes when the entry has been recorded.</returns>
    ValueTask DeadLetterAsync(DeadLetterEntry<T> entry, CancellationToken cancellationToken = default);
}
