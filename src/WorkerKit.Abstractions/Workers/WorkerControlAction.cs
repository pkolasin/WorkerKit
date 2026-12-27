namespace WorkerKit.Abstractions.Workers;

/// <summary>
/// Runtime control action targeting a supervised worker.
/// </summary>
public enum WorkerControlAction
{
    /// <summary>Cancels the current run and immediately starts a new run without backoff delay.</summary>
    Restart = 0,

    /// <summary>Requests the worker to pause cooperatively at its next pause checkpoint.</summary>
    Pause = 1,

    /// <summary>Resumes a paused worker.</summary>
    Resume = 2,

    /// <summary>Stops the worker while keeping it registered so it can be started again later.</summary>
    Stop = 3,

    /// <summary>Starts a stopped or faulted worker.</summary>
    Start = 4,
}
