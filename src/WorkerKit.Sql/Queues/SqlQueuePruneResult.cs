namespace WorkerKit.Sql.Queues;

/// <summary>Rows deleted by <see cref="SqlWorkQueue{T}.PruneAsync"/>.</summary>
/// <param name="CompletedDeleted">Completed rows removed.</param>
/// <param name="DeadLettersDeleted">Dead-letter rows removed.</param>
public sealed record SqlQueuePruneResult(int CompletedDeleted, int DeadLettersDeleted);
