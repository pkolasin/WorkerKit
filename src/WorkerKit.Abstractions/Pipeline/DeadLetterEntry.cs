namespace WorkerKit.Abstractions.Pipeline;

/// <summary>
/// Represents an item moved out of a bounded message queue into a dead-letter sink.
/// </summary>
/// <typeparam name="T">Payload type.</typeparam>
/// <param name="Queue">Name of the queue that dead-lettered the item.</param>
/// <param name="Item">Payload that could not be processed.</param>
/// <param name="Reason">Human-readable reason why the item was dead-lettered.</param>
/// <param name="At">UTC timestamp when the item was dead-lettered.</param>
public sealed record DeadLetterEntry<T>(
    string Queue,
    T Item,
    string Reason,
    DateTimeOffset At);
