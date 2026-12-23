using WorkerKit.Abstractions.Commands;
using WorkerKit.Hosting.Cli;

namespace WorkerKit.Samples.ModularHost.Modules.Audit;

/// <summary>Read-only command summarizing retained and purged audit entries.</summary>
public sealed class AuditSummaryCommand(
    IOptions<AuditOptions> options,
    AuditState state,
    ICommandOutput output) : IWorkerCommand
{
    public static CommandSpec Spec { get; } = new CommandSpec(
        "summary",
        "Summarize retained audit entries and retention policy.")
        .ForAgents(CommandRisk.ReadOnly);

    public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
    {
        _ = args;
        cancellationToken.ThrowIfCancellationRequested();

        var current = options.Value;
        var result = new AuditSummaryResult(
            Enabled: current.Enabled,
            RetentionDays: current.RetentionDays,
            RetainedEntries: state.RetainedEntries,
            PurgedEntries: state.PurgedEntries);

        output.WriteResult(
            result,
            ModularHostJsonContext.Default.AuditSummaryResult,
            static value =>
                $"enabled={value.Enabled} retentionDays={value.RetentionDays} retained={value.RetainedEntries} purged={value.PurgedEntries}");

        return Task.FromResult(ExitCodes.Success);
    }
}

public sealed record AuditSummaryResult(
    bool Enabled,
    int RetentionDays,
    long RetainedEntries,
    long PurgedEntries);
