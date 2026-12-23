namespace WorkerKit.Samples.AspNetCoreHost.Modules.Catalog;

/// <summary>Readiness check for the catalog store.</summary>
public sealed class CatalogStoreHealthCheck(IOptionsMonitor<CatalogOptions> options) : IHealthCheck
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
            ["store"] = current.StoreName,
            ["items"] = current.ItemCount,
        };

        return Task.FromResult(current.ItemCount > 0
            ? HealthCheckResult.Healthy("Catalog store is reachable.", data)
            : HealthCheckResult.Degraded("Catalog store is empty.", data: data));
    }
}
