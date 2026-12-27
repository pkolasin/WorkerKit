namespace WorkerKit.Abstractions.Workers;

/// <summary>Lifecycle state reported for a registered worker.</summary>
public enum WorkerState
{
    /// <summary>The worker is disabled by configuration and will not run.</summary>
    Disabled,

    /// <summary>The worker is initializing before entering its main run loop.</summary>
    Starting,

    /// <summary>The worker is running normally.</summary>
    Running,

    /// <summary>The worker is still alive but degraded (for example, recent failures or inactivity).</summary>
    Degraded,

    /// <summary>The worker has faulted and is waiting to restart or has stopped permanently.</summary>
    Faulted,

    /// <summary>The worker is paused.</summary>
    Paused,

    /// <summary>The worker is shutting down gracefully.</summary>
    Stopping,

    /// <summary>The worker has stopped cleanly.</summary>
    Stopped,
}
