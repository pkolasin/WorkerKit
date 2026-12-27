namespace WorkerKit.Abstractions.Workers;

/// <summary>Kind of lifecycle event delivered to <see cref="IWorkerStateObserver"/>.</summary>
public enum WorkerStateChangeKind
{
    /// <summary>The worker transitioned between lifecycle states.</summary>
    StateChanged,

    /// <summary>The supervisor scheduled a restart after a failure.</summary>
    RestartScheduled,

    /// <summary>The supervisor started a new attempt after a previous failure or recycle.</summary>
    Restarted,

    /// <summary>The worker stopped restarting due to a permanent failure or exhausted restart limit.</summary>
    PermanentlyFaulted,

    /// <summary>The activity watchdog detected that the worker was inactive past its timeout.</summary>
    InactivityDetected,
}
