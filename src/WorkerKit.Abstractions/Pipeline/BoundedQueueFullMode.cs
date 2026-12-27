namespace WorkerKit.Abstractions.Pipeline;

/// <summary>
/// Controls how a bounded in-memory message queue behaves when an enqueue arrives while the queue is at capacity.
/// </summary>
public enum BoundedQueueFullMode
{
    /// <summary>Waits asynchronously until capacity is available or the enqueue timeout / cancellation token triggers.</summary>
    Wait = 0,

    /// <summary>Drops the newly arriving item and leaves existing queued items intact.</summary>
    DropNewest = 1,

    /// <summary>Drops the oldest unpeeked item at the head of the queue to make room for the newly arriving item.</summary>
    DropOldest = 2,

    /// <summary>Rejects the write immediately without modifying the queue.</summary>
    DropWrite = 3,
}
