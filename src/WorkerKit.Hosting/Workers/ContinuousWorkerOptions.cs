namespace WorkerKit.Hosting.Workers;

/// <summary>Configuration bound from <c>Workers:Continuous:{workerName}</c> for a <see cref="ContinuousWorker"/>.</summary>
public sealed class ContinuousWorkerOptions
{
    /// <summary>Root configuration section name. The value is <c>Workers:Continuous</c>.</summary>
    public const string SectionName = "Workers:Continuous";

    /// <summary>When <see langword="false"/>, the worker enters <see cref="WorkerKit.Abstractions.Workers.WorkerState.Disabled"/> and does not start. Default is <see langword="true"/>.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Supervision restart policy for the worker.</summary>
    public WorkerRestartPolicy Restart { get; set; } = new();

    /// <summary>Activity watchdog settings for the worker.</summary>
    public ActivityWatchdogOptions Watchdog { get; set; } = new();

    internal bool HasSection { get; set; }
}
