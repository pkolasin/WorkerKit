using WorkerKit.Abstractions.Commands;
using WorkerKit.Abstractions.Queues;
using WorkerKit.Hosting.Cli;
using WorkerKit.Sql.Queues;

namespace WorkerKit.Samples.Vies.Queue;

/// <summary>Prints VIES queue depth. SQL storage reports full <see cref="SqlQueueStats"/>.</summary>
public sealed class ViesStatsCommand(
    IWorkQueue<ViesQueuePayload> queue,
    IServiceProvider services,
    ICommandOutput output) : IWorkerCommand
{
    public static CommandSpec Spec { get; } = new("stats", "Show VIES queue depth.");

    public async Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
    {
        _ = args;
        ViesStatsResult result;
        if (services.GetService<ViesQueueRuntime>()?.Sql is { } sql)
        {
            var stats = await sql.GetStatsAsync(cancellationToken).ConfigureAwait(false);
            result = new ViesStatsResult(stats.Pending, stats.Delayed, stats.Processing, stats.DeadLettered, stats.Completed);
        }
        else
        {
            var pending = await queue.GetPendingCountAsync(cancellationToken).ConfigureAwait(false) ?? 0;
            result = new ViesStatsResult(pending, 0, 0, 0, 0);
        }

        output.WriteResult(
            result,
            ViesJsonContext.Default.ViesStatsResult,
            value => $"pending={value.Pending} delayed={value.Delayed} processing={value.Processing} dead={value.DeadLettered} completed={value.Completed}");
        return ExitCodes.Success;
    }
}
