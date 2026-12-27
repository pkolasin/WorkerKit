namespace WorkerKit.Abstractions.Workers;

/// <summary>
/// Point-in-time status snapshot for a single registered worker.
/// </summary>
/// <param name="Name">Unique worker name.</param>
/// <param name="Kind">Execution model of the worker.</param>
/// <param name="Type">Configured worker type name for multi-instance workers, or <see langword="null"/> for static workers.</param>
/// <param name="State">Current lifecycle state.</param>
/// <param name="Since">UTC instant when the worker entered <paramref name="State"/>.</param>
/// <param name="LastActivity">UTC instant of the last recorded activity, or <see langword="null"/> when none has been recorded.</param>
/// <param name="LastSuccess">UTC instant of the last recorded success, or <see langword="null"/> when none has been recorded.</param>
/// <param name="LastError">Redacted text of the last recorded error, or <see langword="null"/> when none is recorded.</param>
/// <param name="RestartCount">Number of supervised restarts recorded for the worker.</param>
/// <param name="ConsecutiveFailures">Number of consecutive failures recorded for the worker.</param>
/// <param name="Details">Redacted key-value diagnostic details reported by the worker.</param>
public sealed record WorkerStatusSnapshot(
    string Name,
    WorkerKind Kind,
    string? Type,
    WorkerState State,
    DateTimeOffset Since,
    DateTimeOffset? LastActivity,
    DateTimeOffset? LastSuccess,
    string? LastError,
    int RestartCount,
    int ConsecutiveFailures,
    IReadOnlyDictionary<string, string> Details);
