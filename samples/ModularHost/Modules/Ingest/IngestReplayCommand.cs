using WorkerKit.Abstractions.Commands;
using WorkerKit.Hosting.Cli;

namespace WorkerKit.Samples.ModularHost.Modules.Ingest;

/// <summary>Mutating command that replays recent ingest batches with dry-run support.</summary>
public sealed class IngestReplayCommand(
    IOptions<IngestOptions> options,
    IngestState state,
    ILogger<IngestReplayCommand> logger,
    ICommandOutput output) : IWorkerCommand
{
    public static readonly CommandOption<int> Count = new("--count", "Number of recent batches to replay (defaults to 1).");

    public static readonly CommandOption<bool> DryRun = new("--dry-run", "Preview the replay without mutating ingest state.");

    public static CommandSpec Spec { get; } = new CommandSpec(
        "replay",
        "Replay recent ingest batches from the configured source.")
    {
        Count,
        DryRun,
    }.ForAgents(CommandRisk.Mutating, dryRun: true);

    public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var requested = args.Get(Count);
        var batches = requested > 0 ? requested : 1;
        var dryRun = args.Get(DryRun);
        var totalReplayed = dryRun ? state.BatchesReplayed : state.RecordReplay(batches);

        logger.LogInformation(
            "Ingest replay {Mode} for {SourceName}: {Batches} batch(es)",
            dryRun ? "preview" : "executed",
            options.Value.SourceName,
            batches);

        var result = new IngestReplayResult(
            SourceName: options.Value.SourceName,
            RequestedBatches: batches,
            DryRun: dryRun,
            TotalReplayed: totalReplayed);

        output.WriteResult(
            result,
            ModularHostJsonContext.Default.IngestReplayResult,
            static value =>
                $"source={value.SourceName} batches={value.RequestedBatches} dryRun={value.DryRun} totalReplayed={value.TotalReplayed}");

        return Task.FromResult(ExitCodes.Success);
    }
}

public sealed record IngestReplayResult(
    string SourceName,
    int RequestedBatches,
    bool DryRun,
    long TotalReplayed);
