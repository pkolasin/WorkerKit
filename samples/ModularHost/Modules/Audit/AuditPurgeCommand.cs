using WorkerKit.Abstractions.Commands;
using WorkerKit.Hosting.Cli;

namespace WorkerKit.Samples.ModularHost.Modules.Audit;

/// <summary>
/// Destructive command that permanently removes old audit entries.
/// In MCP, <see cref="CommandRisk.Destructive"/> automatically requires <c>confirm: true</c>.
/// </summary>
public sealed class AuditPurgeCommand(
    IOptions<AuditOptions> options,
    AuditState state,
    ILogger<AuditPurgeCommand> logger,
    ICommandOutput output) : IWorkerCommand
{
    public static readonly CommandOption<int> OlderThanDays = new(
        "--older-than-days",
        "Purge audit entries older than this many days (defaults to Audit:RetentionDays).");

    public static CommandSpec Spec { get; } = new CommandSpec(
        "purge",
        "Permanently delete audit entries older than the retention threshold.")
    {
        OlderThanDays,
    }.ForAgents(CommandRisk.Destructive);

    public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var requested = args.Get(OlderThanDays);
        var thresholdDays = requested > 0 ? requested : options.Value.RetentionDays;
        var removed = state.Purge(thresholdDays);

        logger.LogWarning(
            "Audit purge removed {RemovedEntries} entries older than {ThresholdDays} days",
            removed,
            thresholdDays);

        var result = new AuditPurgeResult(
            OlderThanDays: thresholdDays,
            RemovedEntries: removed,
            RemainingEntries: state.RetainedEntries);

        output.WriteResult(
            result,
            ModularHostJsonContext.Default.AuditPurgeResult,
            static value =>
                $"olderThanDays={value.OlderThanDays} removed={value.RemovedEntries} remaining={value.RemainingEntries}");

        return Task.FromResult(ExitCodes.Success);
    }
}

public sealed record AuditPurgeResult(
    int OlderThanDays,
    long RemovedEntries,
    long RemainingEntries);
