using WorkerKit.Abstractions.Commands;
using WorkerKit.Hosting.Cli;

namespace WorkerKit.Samples.ModularHost.Modules.Ingest;

/// <summary>Read-only command reporting ingest configuration and counters.</summary>
public sealed class IngestStatusCommand(
    IOptions<IngestOptions> options,
    IngestState state,
    ICommandOutput output) : IWorkerCommand
{
    public static CommandSpec Spec { get; } = new CommandSpec(
        "status",
        "Report ingest module configuration and processed batch counters.")
        .ForAgents(CommandRisk.ReadOnly);

    public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
    {
        _ = args;
        cancellationToken.ThrowIfCancellationRequested();

        var current = options.Value;
        var result = new IngestStatusResult(
            Enabled: current.Enabled,
            SourceName: current.SourceName,
            BatchSize: current.BatchSize,
            PollIntervalSeconds: current.PollIntervalSeconds,
            BatchesProcessed: state.BatchesProcessed,
            BatchesReplayed: state.BatchesReplayed);

        output.WriteResult(
            result,
            ModularHostJsonContext.Default.IngestStatusResult,
            static value =>
                $"source={value.SourceName} enabled={value.Enabled} batchSize={value.BatchSize} processed={value.BatchesProcessed} replayed={value.BatchesReplayed}");

        return Task.FromResult(ExitCodes.Success);
    }
}

public sealed record IngestStatusResult(
    bool Enabled,
    string SourceName,
    int BatchSize,
    int PollIntervalSeconds,
    long BatchesProcessed,
    long BatchesReplayed);
