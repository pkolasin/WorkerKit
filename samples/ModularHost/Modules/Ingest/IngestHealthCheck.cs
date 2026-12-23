namespace WorkerKit.Samples.ModularHost.Modules.Ingest;

/// <summary>Health check reporting ingest module readiness and batch counters.</summary>
public sealed class IngestHealthCheck(
    IOptionsMonitor<IngestOptions> options,
    IngestState state) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        _ = context;
        _ = cancellationToken;

        var current = options.CurrentValue;
        var data = new Dictionary<string, object>
        {
            ["enabled"] = current.Enabled,
            ["sourceName"] = current.SourceName,
            ["batchesProcessed"] = state.BatchesProcessed,
            ["batchesReplayed"] = state.BatchesReplayed,
        };

        return Task.FromResult(HealthCheckResult.Healthy("Ingest module is ready.", data));
    }
}
