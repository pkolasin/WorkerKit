namespace WorkerKit.Sql.Queues;

/// <summary>Depth counters for one logical SQL queue.</summary>
/// <param name="Pending">Items that can be claimed now.</param>
/// <param name="Delayed">Pending items whose available time is still in the future.</param>
/// <param name="Processing">Items with a live lease.</param>
/// <param name="DeadLettered">Items quarantined by <c>FailAsync</c>.</param>
/// <param name="Completed">Items retained after completion when <see cref="SqlQueueOptions.DeleteOnComplete"/> is false.</param>
public sealed record SqlQueueStats(
    long Pending,
    long Delayed,
    long Processing,
    long DeadLettered,
    long Completed);
