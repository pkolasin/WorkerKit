using WorkerKit.Abstractions.Pipeline;

namespace WorkerKit.Hosting.Pipeline;

/// <summary>
/// Configuration options for <see cref="BoundedMemoryQueue{T}"/>.
/// </summary>
public sealed class BoundedQueueOptions
{
    /// <summary>Maximum number of items held in the queue at one time. Default is 1000.</summary>
    public int Capacity { get; set; } = 1000;

    /// <summary>Behavior when an enqueue arrives while the queue is full. Default is <see cref="BoundedQueueFullMode.Wait"/>.</summary>
    public BoundedQueueFullMode FullMode { get; set; } = BoundedQueueFullMode.Wait;

    /// <summary>Optional timeout for <see cref="BoundedQueueFullMode.Wait"/>. Null waits until capacity is available or canceled.</summary>
    public TimeSpan? EnqueueTimeout { get; set; }

    /// <summary>Maximum number of entries retained by the default <see cref="InMemoryDeadLetterSink{T}"/>. Default is 100.</summary>
    public int DeadLetterCapacity { get; set; } = 100;
}
