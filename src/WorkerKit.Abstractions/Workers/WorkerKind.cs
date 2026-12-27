namespace WorkerKit.Abstractions.Workers;

/// <summary>Execution model of a registered worker.</summary>
public enum WorkerKind
{
    /// <summary>Runs on a fixed interval (<c>PeriodicWorker</c>).</summary>
    Periodic,

    /// <summary>Runs on a cron schedule (<c>ScheduledWorker</c>).</summary>
    Scheduled,

    /// <summary>Drains items from a work queue (<c>QueueWorker&lt;T&gt;</c>).</summary>
    Queue,

    /// <summary>Runs a continuous supervised loop (<c>ContinuousWorker</c>).</summary>
    Continuous,
}
