namespace WorkerKit.Hosting.Workers;

/// <summary>
/// Options for configuration-driven multi-instance continuous workers bound from <c>Workers:Instances</c>.
/// </summary>
public sealed class ConfiguredWorkersOptions
{
    /// <summary>Default configuration section name. The value is <c>Workers:Instances</c>.</summary>
    public const string SectionName = "Workers:Instances";

    /// <summary>
    /// When <see langword="true"/>, unrecognized configuration keys on an instance whose type does not register a custom validator fail validation.
    /// Unknown keys under <c>Restart</c> and <c>Watchdog</c> always fail validation. Default is <see langword="true"/>.
    /// </summary>
    public bool RejectUnknownKeys { get; set; } = true;

    /// <summary>Bound worker instances keyed by instance name (case-insensitive).</summary>
    public Dictionary<string, ConfiguredWorkerInstanceOptions> Instances { get; } = new(StringComparer.OrdinalIgnoreCase);

    internal string BoundSectionPath { get; set; } = SectionName;

    internal List<string> DuplicateNames { get; } = [];
}

/// <summary>Common configuration keys bound for a single configured worker instance.</summary>
public sealed class ConfiguredWorkerInstanceOptions
{
    /// <summary>Instance name (configuration key).</summary>
    public string Name { get; set; } = "";

    /// <summary>Registered worker type name.</summary>
    public string Type { get; set; } = "";

    /// <summary>Whether the instance is enabled. Default is <see langword="true"/>.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Restart policy bound from <c>Restart</c>.</summary>
    public WorkerRestartPolicy Restart { get; set; } = new();

    /// <summary>Watchdog options bound from <c>Watchdog</c>.</summary>
    public ActivityWatchdogOptions Watchdog { get; set; } = new();

    internal bool HasRestart { get; set; }

    internal bool HasWatchdog { get; set; }

    internal string SectionPath { get; set; } = "";
}
