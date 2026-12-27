namespace WorkerKit.Abstractions.Workers;

/// <summary>
/// Outcome of a runtime control action issued through <see cref="IWorkerController"/>.
/// </summary>
public enum WorkerControlOutcome
{
    /// <summary>The requested state transition completed.</summary>
    Applied = 0,

    /// <summary>The control request was accepted and is in progress (for example, cooperative pause pending).</summary>
    Accepted = 1,

    /// <summary>No worker with the given name was found.</summary>
    NotFound = 2,

    /// <summary>The worker exists but does not support runtime control actions.</summary>
    NotSupported = 3,

    /// <summary>The worker is in a state that does not allow the requested action.</summary>
    InvalidState = 4,

    /// <summary>The control operation did not complete within its timeout.</summary>
    TimedOut = 5,

    /// <summary>The control channel or host is currently unavailable.</summary>
    Unavailable = 6,
}
