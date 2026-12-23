using WorkerKit.Hosting.Workers;

namespace WorkerKit.Samples.ModularHost.Modules.Ingest;

/// <summary>Periodic worker that simulates pulling batches from the configured ingest source.</summary>
public sealed class IngestWorker(
    WorkerContext context,
    IOptionsMonitor<IngestOptions> options,
    IngestState state) : PeriodicWorker(context)
{
    protected override string WorkerName => "ingest";

    protected override bool IsEnabled => options.CurrentValue.Enabled;

    protected override TimeSpan Interval => TimeSpan.FromSeconds(options.CurrentValue.PollIntervalSeconds);

    protected override Task<int> RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        _ = services;
        cancellationToken.ThrowIfCancellationRequested();

        var current = options.CurrentValue;
        state.RecordBatch(Context.Time.GetUtcNow());
        Logger.LogInformation(
            "Ingest module processed batch {BatchNumber} from {SourceName} (size {BatchSize})",
            state.BatchesProcessed,
            current.SourceName,
            current.BatchSize);
        return Task.FromResult(current.BatchSize);
    }
}
