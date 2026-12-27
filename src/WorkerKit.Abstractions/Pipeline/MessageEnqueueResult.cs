namespace WorkerKit.Abstractions.Pipeline;

/// <summary>
/// Outcome of an enqueue attempt into a bounded queue or message router target.
/// </summary>
public enum MessageEnqueueResult
{
    /// <summary>The item was accepted into the queue.</summary>
    Enqueued = 0,

    /// <summary>The newly arriving item was dropped because the queue was full (<see cref="BoundedQueueFullMode.DropNewest"/>).</summary>
    DroppedNewest = 1,

    /// <summary>An older unpeeked item was evicted to make room and the new item was enqueued (<see cref="BoundedQueueFullMode.DropOldest"/>).</summary>
    DroppedOldest = 2,

    /// <summary>The write was rejected because the queue was full or timed out waiting for capacity.</summary>
    DroppedWrite = 3,

    /// <summary>The queue has been completed and no longer accepts new items.</summary>
    Completed = 4,
}
