using WorkerKit.Hosting.Health;

namespace WorkerKit.Samples.SpectreDashboard;

/// <summary>Serializable point-in-time snapshot rendered by <see cref="DashboardCommand"/>.</summary>
public sealed record DashboardSnapshot(
    string AppName,
    string InstanceName,
    string Mode,
    DateTimeOffset Timestamp,
    double UptimeSeconds,
    int RefreshMs,
    string OverallStatus,
    int ExitCode,
    bool Interactive,
    DashboardInspectInfo? Inspect,
    IReadOnlyList<DashboardHealthEntry> HealthChecks,
    IReadOnlyList<DashboardWorkerMetric> Metrics,
    IReadOnlyList<DashboardHeartbeatEntry> Heartbeats);

/// <summary>Details populated in <c>--mode inspect</c> from <c>health.json</c> or a loopback URL.</summary>
public sealed record DashboardInspectInfo(
    string Source,
    string Kind,
    double AgeSeconds,
    double StaleAfterSeconds,
    string Message);

/// <summary>One health check entry in the dashboard table.</summary>
public sealed record DashboardHealthEntry(
    string Name,
    string Status,
    double DurationMs,
    string? Description);

/// <summary>Aggregated metrics for one worker from the <c>WorkerKit</c> meter.</summary>
public sealed record DashboardWorkerMetric(
    string Worker,
    long Iterations,
    long FailedIterations,
    long ItemsProcessed,
    double AvgDurationMs,
    double LastDurationMs,
    long? QueuePending,
    DateTimeOffset? LastSuccessUtc);

/// <summary>Heartbeat entry from <c>IWorkerHeartbeat.Snapshot()</c>.</summary>
public sealed record DashboardHeartbeatEntry(
    string Worker,
    DateTimeOffset? LastSuccessUtc,
    double IntervalMs,
    double GraceMs,
    int ConsecutiveFailures,
    string? LastError);

/// <summary>AOT-safe source-generated JSON context for <see cref="DashboardSnapshot"/>.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(DashboardSnapshot))]
[JsonSerializable(typeof(HealthReportFileDocument))]
internal sealed partial class DashboardJsonContext : JsonSerializerContext;
