namespace WorkerKit.Samples.ModularHost.Modules.Audit;

/// <summary>Health check reporting audit module readiness and retention counters.</summary>
public sealed class AuditHealthCheck(
    IOptionsMonitor<AuditOptions> options,
    AuditState state) : IHealthCheck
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
            ["retentionDays"] = current.RetentionDays,
            ["retainedEntries"] = state.RetainedEntries,
            ["purgedEntries"] = state.PurgedEntries,
        };

        return Task.FromResult(HealthCheckResult.Healthy("Audit module is ready.", data));
    }
}
