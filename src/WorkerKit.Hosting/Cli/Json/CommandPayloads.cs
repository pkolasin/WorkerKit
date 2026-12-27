namespace WorkerKit.Hosting.Cli;

/// <summary>JSON payload for <c>version</c>.</summary>
internal sealed class VersionPayload
{
    public string Name { get; set; } = "";

    public string Version { get; set; } = "";
}

/// <summary>JSON payload for a successful <c>check-config</c>.</summary>
internal sealed class CheckConfigReport
{
    public string Environment { get; set; } = "";

    public string ContentRoot { get; set; } = "";

    public string Instance { get; set; } = "";

    public string InstallDirectory { get; set; } = "";

    public string InstanceDirectory { get; set; } = "";

    public string LogDirectory { get; set; } = "";

    public string DataDirectory { get; set; } = "";

    public string TempDirectory { get; set; } = "";

    public string LogFile { get; set; } = "";

    public string LogWriter { get; set; } = "";

    public Dictionary<string, string> Settings { get; set; } = [];

    public string TelemetryService { get; set; } = "";

    public string TelemetryVersion { get; set; } = "";

    public string TelemetryInstance { get; set; } = "";

    public string OtlpExporter { get; set; } = "";

    public string HealthEndpoints { get; set; } = "";

    public string HealthFile { get; set; } = "";

    public List<string> Notes { get; set; } = [];
}

/// <summary>JSON payload for <c>modules</c>.</summary>
internal sealed class ModulesPayload
{
    public List<ModulePayload> Modules { get; set; } = [];
}

/// <summary>One module in the <c>modules</c> JSON payload.</summary>
internal sealed class ModulePayload
{
    public string Name { get; set; } = "";

    public string? Description { get; set; }

    public string? Version { get; set; }

    public List<string> CommandGroups { get; set; } = [];

    public List<string> HealthCheckPrefixes { get; set; } = [];

    public List<string> WorkerTypes { get; set; } = [];
}
