using Microsoft.Extensions.Diagnostics.HealthChecks;
using WorkerKit.Abstractions.Workers;

namespace WorkerKit.Hosting.Health;

/// <summary>Maps <see cref="WorkerState"/> values to <see cref="HealthStatus"/> and aggregates them.</summary>
public static class WorkerStatusRules
{
    /// <summary>
    /// Evaluates a single <see cref="WorkerState"/>.
    /// <see cref="WorkerState.Running"/>, <see cref="WorkerState.Starting"/>, <see cref="WorkerState.Disabled"/>,
    /// <see cref="WorkerState.Stopping"/>, and <see cref="WorkerState.Stopped"/> map to <see cref="HealthStatus.Healthy"/>;
    /// <see cref="WorkerState.Degraded"/> and <see cref="WorkerState.Paused"/> map to <see cref="HealthStatus.Degraded"/>;
    /// <see cref="WorkerState.Faulted"/> maps to <see cref="HealthStatus.Unhealthy"/>.
    /// </summary>
    /// <param name="state">Worker lifecycle state.</param>
    /// <returns>Corresponding <see cref="HealthStatus"/>.</returns>
    public static HealthStatus Evaluate(WorkerState state) => state switch
    {
        WorkerState.Faulted => HealthStatus.Unhealthy,
        WorkerState.Degraded or WorkerState.Paused => HealthStatus.Degraded,
        _ => HealthStatus.Healthy,
    };

    /// <summary>Aggregates the worst <see cref="HealthStatus"/> across <paramref name="snapshots"/>. An empty collection is Healthy.</summary>
    /// <param name="snapshots">Worker snapshots to evaluate.</param>
    /// <returns>The worst status among all workers.</returns>
    public static HealthStatus Aggregate(IEnumerable<WorkerStatusSnapshot> snapshots)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        var worst = HealthStatus.Healthy;
        foreach (var snapshot in snapshots)
        {
            worst = WorkerHeartbeatRules.Worse(worst, Evaluate(snapshot.State));
        }

        return worst;
    }
}
