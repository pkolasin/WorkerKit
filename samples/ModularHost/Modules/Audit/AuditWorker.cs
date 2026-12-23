using WorkerKit.Hosting.Workers;

namespace WorkerKit.Samples.ModularHost.Modules.Audit;

/// <summary>Periodic worker that records audit sweep checkpoints.</summary>
public sealed class AuditWorker(
    WorkerContext context,
    IOptionsMonitor<AuditOptions> options,
    AuditState state) : PeriodicWorker(context)
{
    protected override string WorkerName => "audit";

    protected override bool IsEnabled => options.CurrentValue.Enabled;

    protected override TimeSpan Interval => TimeSpan.FromSeconds(options.CurrentValue.PollIntervalSeconds);

    protected override Task<int> RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        _ = services;
        cancellationToken.ThrowIfCancellationRequested();

        state.RecordSweep(Context.Time.GetUtcNow());
        Logger.LogInformation(
            "Audit module sweep completed: retained={RetainedEntries} retentionDays={RetentionDays}",
            state.RetainedEntries,
            options.CurrentValue.RetentionDays);
        return Task.FromResult(1);
    }
}
