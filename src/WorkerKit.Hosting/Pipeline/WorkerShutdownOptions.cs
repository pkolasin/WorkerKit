namespace WorkerKit.Hosting.Pipeline;

/// <summary>
/// Configuration options for two-phase ordered pipeline shutdown (<c>Workers:Shutdown</c>).
/// </summary>
public sealed class WorkerShutdownOptions
{
    /// <summary>Default configuration section path. The value is <c>Workers:Shutdown</c>.</summary>
    public const string SectionName = "Workers:Shutdown";

    /// <summary>Maximum time allowed for <c>Input</c>-phase workers to stop before draining begins. Default is 10 seconds.</summary>
    public TimeSpan InputStopTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Maximum time allowed for registered queues to drain before <c>Output</c>-phase workers are stopped. Default is 15 seconds.</summary>
    public TimeSpan ShutdownDrainTimeout { get; set; } = TimeSpan.FromSeconds(15);
}
