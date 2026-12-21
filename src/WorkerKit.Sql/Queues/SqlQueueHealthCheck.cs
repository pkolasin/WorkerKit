using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace WorkerKit.Sql.Queues;

/// <summary>
/// Readiness probe for <see cref="SqlWorkQueue{T}"/>.
/// The check opens the queue connection, ensures the schema, and can degrade when pending or dead-letter counts cross configured thresholds.
/// </summary>
/// <typeparam name="T">Payload type of the queue being probed.</typeparam>
public sealed class SqlQueueHealthCheck<T> : IHealthCheck
{
    private readonly SqlWorkQueue<T> _queue;

    /// <summary>Stores the queue to probe.</summary>
    /// <param name="queue">Queue whose connection, schema, and optional depth thresholds are checked.</param>
    /// <exception cref="ArgumentNullException"><paramref name="queue"/> is null.</exception>
    public SqlQueueHealthCheck(SqlWorkQueue<T> queue)
    {
        ArgumentNullException.ThrowIfNull(queue);
        _queue = queue;
    }

    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        _ = context;
        try
        {
            await _queue.EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
            var stats = await _queue.GetStatsAsync(cancellationToken).ConfigureAwait(false);
            var options = _queue.Options;
            if (options.DegradedPendingCount is { } pendingLimit && stats.Pending >= pendingLimit)
            {
                return HealthCheckResult.Degraded(
                    $"SQL queue '{_queue.Name}' pending count {stats.Pending} reached {pendingLimit}.");
            }

            if (options.DegradedDeadLetterCount is { } deadLimit && stats.DeadLettered >= deadLimit)
            {
                return HealthCheckResult.Degraded(
                    $"SQL queue '{_queue.Name}' dead-letter count {stats.DeadLettered} reached {deadLimit}.");
            }

            return HealthCheckResult.Healthy($"SQL queue '{_queue.Name}' answered.");
        }
        catch (Exception exception)
        {
            return HealthCheckResult.Unhealthy("SQL queue probe failed: " + exception.Message, exception);
        }
    }
}
