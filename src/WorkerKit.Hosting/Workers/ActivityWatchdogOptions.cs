namespace WorkerKit.Hosting.Workers;

/// <summary>Configuration for the inactivity watchdog attached to a <see cref="ContinuousWorker"/>.</summary>
public sealed class ActivityWatchdogOptions
{
    /// <summary>Maximum time allowed without activity before the watchdog triggers, or <see langword="null"/> to disable the watchdog.</summary>
    public TimeSpan? InactivityTimeout { get; set; }

    /// <summary>Action taken when inactivity exceeds <see cref="InactivityTimeout"/>. Default is <see cref="InactivityAction.MarkDegraded"/>.</summary>
    public InactivityAction Action { get; set; } = InactivityAction.MarkDegraded;

    /// <summary>How often the watchdog checks elapsed time since the last activity. Default is 5 seconds.</summary>
    public TimeSpan CheckInterval { get; set; } = TimeSpan.FromSeconds(5);

    internal ActivityWatchdogOptions Clone() => new()
    {
        InactivityTimeout = InactivityTimeout,
        Action = Action,
        CheckInterval = CheckInterval,
    };
}
