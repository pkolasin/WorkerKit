using Microsoft.Extensions.Diagnostics.HealthChecks;
using WorkerKit.Abstractions.Workers;

namespace WorkerKit.Hosting.Health;

/// <summary>
/// Health check (<c>worker-status</c>) that evaluates <see cref="IWorkerStatusRegistry.Snapshot"/> using <see cref="WorkerStatusRules"/>.
/// An empty registry is Healthy.
/// </summary>
public sealed class WorkerStatusHealthCheck : IHealthCheck
{
    private readonly IWorkerStatusRegistry _registry;

    /// <summary>Stores the worker status registry.</summary>
    /// <param name="registry">Registry providing current worker status snapshots.</param>
    public WorkerStatusHealthCheck(IWorkerStatusRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        _registry = registry;
    }

    /// <inheritdoc />
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var snapshots = _registry.Snapshot();
        var data = new Dictionary<string, object>(StringComparer.Ordinal);
        var worst = HealthStatus.Healthy;

        foreach (var worker in snapshots)
        {
            var status = WorkerStatusRules.Evaluate(worker.State);
            worst = WorkerHeartbeatRules.Worse(worst, status);
            data[worker.Name] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["kind"] = worker.Kind.ToString(),
                ["type"] = worker.Type,
                ["state"] = worker.State.ToString(),
                ["status"] = status.ToString(),
                ["since"] = worker.Since,
                ["lastActivity"] = worker.LastActivity,
                ["lastSuccess"] = worker.LastSuccess,
                ["lastError"] = worker.LastError,
                ["restartCount"] = worker.RestartCount,
                ["consecutiveFailures"] = worker.ConsecutiveFailures,
                ["details"] = worker.Details,
            };
        }

        return Task.FromResult(new HealthCheckResult(worst, "worker status", data: data));
    }
}
