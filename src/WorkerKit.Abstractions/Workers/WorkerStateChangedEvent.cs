namespace WorkerKit.Abstractions.Workers;

/// <summary>
/// Event payload delivered to <see cref="IWorkerStateObserver"/> when a worker changes state or undergoes supervision.
/// </summary>
/// <param name="WorkerName">Worker name.</param>
/// <param name="Kind">Execution model of the worker.</param>
/// <param name="Type">Configured worker type name, or <see langword="null"/> for static workers.</param>
/// <param name="ChangeKind">Kind of lifecycle event.</param>
/// <param name="PreviousState">Lifecycle state before this event.</param>
/// <param name="CurrentState">Lifecycle state after this event.</param>
/// <param name="Timestamp">UTC instant when the event occurred.</param>
/// <param name="Reason">Optional redacted reason describing the transition or event.</param>
/// <param name="Error">Optional redacted error text associated with the event.</param>
/// <param name="RestartCount">Current supervised restart count.</param>
/// <param name="RetryDelay">Planned delay before the next restart attempt, when <paramref name="ChangeKind"/> is <see cref="WorkerStateChangeKind.RestartScheduled"/>.</param>
public sealed record WorkerStateChangedEvent(
    string WorkerName,
    WorkerKind Kind,
    string? Type,
    WorkerStateChangeKind ChangeKind,
    WorkerState PreviousState,
    WorkerState CurrentState,
    DateTimeOffset Timestamp,
    string? Reason = null,
    string? Error = null,
    int RestartCount = 0,
    TimeSpan? RetryDelay = null);
