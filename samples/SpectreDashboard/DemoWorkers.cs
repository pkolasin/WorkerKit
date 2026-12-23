using WorkerKit.Abstractions.Queues;
using WorkerKit.Hosting.Workers;

namespace WorkerKit.Samples.SpectreDashboard;

/// <summary>
/// Thread-safe simulated queue depth exposed as <see cref="IQueuePendingSource"/> for <c>worker.queue.pending</c>.
/// Kept separate from <see cref="IngestDemoWorker"/> so <c>WorkerTelemetry</c> can observe it without circular DI dependencies.
/// </summary>
public sealed class DemoQueueState : IQueuePendingSource
{
    private long _pending = 18;

    public string Name => IngestDemoWorker.DemoWorkerName;

    public long? PendingCount => Interlocked.Read(ref _pending);

    public long Advance(int batch)
    {
        var current = Interlocked.Add(ref _pending, -batch);
        if (current < 4)
        {
            current = Interlocked.Add(ref _pending, 16);
        }

        return current;
    }
}

/// <summary>
/// Lightweight in-process periodic worker simulating an ingestion queue for <c>dashboard --mode demo</c>.
/// </summary>
public sealed class IngestDemoWorker(WorkerContext context, DemoQueueState queue) : PeriodicWorker(context)
{
    public const string DemoWorkerName = "ingest-worker";

    private volatile bool _suppressTickLogs;

    /// <summary>When true, per-tick console logs are skipped (used while a Spectre.Console Live session owns the terminal).</summary>
    public bool SuppressTickLogs
    {
        get => _suppressTickLogs;
        set => _suppressTickLogs = value;
    }

    private int _cycle;

    protected override string WorkerName => DemoWorkerName;

    protected override TimeSpan Interval => TimeSpan.FromMilliseconds(350);

    protected override Task<int> RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        _ = services;
        cancellationToken.ThrowIfCancellationRequested();

        var tick = Interlocked.Increment(ref _cycle);
        var batch = 3 + (tick % 4);
        var current = queue.Advance(batch);

        if (!SuppressTickLogs)
        {
            Logger.LogInformation(
            "Demo worker {Worker} processed {Items} items ({Pending} pending)",
            WorkerName,
            batch,
            current);
        }

        return Task.FromResult(batch);
    }
}

/// <summary>
/// Second lightweight in-process periodic worker for <c>dashboard --mode demo</c>.
/// </summary>
public sealed class SyncDemoWorker(WorkerContext context) : PeriodicWorker(context)
{
    private volatile bool _suppressTickLogs;

    /// <summary>When true, per-tick console logs are skipped (used while a Spectre.Console Live session owns the terminal).</summary>
    public bool SuppressTickLogs
    {
        get => _suppressTickLogs;
        set => _suppressTickLogs = value;
    }

    private int _cycle;

    protected override string WorkerName => "sync-worker";

    protected override TimeSpan Interval => TimeSpan.FromMilliseconds(500);

    protected override Task<int> RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        _ = services;
        cancellationToken.ThrowIfCancellationRequested();

        var tick = Interlocked.Increment(ref _cycle);
        var batch = 1 + (tick % 3);

        if (!SuppressTickLogs)
        {
            Logger.LogInformation(
            "Demo worker {Worker} synchronized {Items} records (cycle {Cycle})",
            WorkerName,
            batch,
            tick);
        }

        return Task.FromResult(batch);
    }
}
