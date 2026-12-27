namespace WorkerKit.Abstractions.Queues;

/// <summary>
/// Thrown when enqueuing into a work queue would exceed its configured capacity or pending item limit.
/// </summary>
public sealed class WorkQueueFullException : InvalidOperationException
{
    /// <summary>Creates a new <see cref="WorkQueueFullException"/>.</summary>
    /// <param name="queueName">Name of the queue that rejected the enqueue.</param>
    /// <param name="maxPendingItems">Configured pending item or capacity limit.</param>
    /// <param name="message">Optional custom error message.</param>
    public WorkQueueFullException(string queueName, long maxPendingItems, string? message = null)
        : base(message ?? $"Work queue '{queueName}' is full (limit: {maxPendingItems}).")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queueName);
        QueueName = queueName;
        MaxPendingItems = maxPendingItems;
    }

    /// <summary>Name of the queue that rejected the enqueue.</summary>
    public string QueueName { get; }

    /// <summary>Configured pending item or capacity limit.</summary>
    public long MaxPendingItems { get; }
}
