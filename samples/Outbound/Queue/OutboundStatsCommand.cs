using WorkerKit.Abstractions.Commands;
using WorkerKit.Abstractions.Queues;
using WorkerKit.Hosting.Cli;
using WorkerKit.Sql.Queues;

namespace WorkerKit.Samples.Outbound.Queue;

/// <summary>Prints outbound queue depth. SQLite storage reports full <see cref="SqlQueueStats"/>.</summary>
public sealed class OutboundStatsCommand(
    IWorkQueue<OutboundMessage> queue,
    IServiceProvider services,
    ICommandOutput output) : IWorkerCommand
{
    public static CommandSpec Spec { get; } = new("stats", "Show outbound queue depth.");

    public async Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
    {
        _ = args;
        OutboundStatsResult result;
        if (services.GetService<SqlWorkQueue<OutboundMessage>>() is { } sql)
        {
            var stats = await sql.GetStatsAsync(cancellationToken).ConfigureAwait(false);
            result = new OutboundStatsResult(stats.Pending, stats.Delayed, stats.Processing, stats.DeadLettered, stats.Completed);
        }
        else
        {
            var pending = await queue.GetPendingCountAsync(cancellationToken).ConfigureAwait(false) ?? 0;
            result = new OutboundStatsResult(pending, 0, 0, 0, 0);
        }

        output.WriteResult(
            result,
            OutboundJsonContext.Default.OutboundStatsResult,
            value => $"pending={value.Pending} delayed={value.Delayed} processing={value.Processing} dead={value.DeadLettered} completed={value.Completed}");
        return ExitCodes.Success;
    }
}
