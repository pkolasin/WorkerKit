namespace WorkerKit.Samples.ModularHost.Modules.Ingest;

/// <summary>Lightweight in-memory counters shared by the ingest worker, health check, and CLI commands.</summary>
public sealed class IngestState
{
    private long _batchesProcessed;
    private long _batchesReplayed;
    private DateTimeOffset? _lastRunUtc;

    public long BatchesProcessed => Volatile.Read(ref _batchesProcessed);

    public long BatchesReplayed => Volatile.Read(ref _batchesReplayed);

    public DateTimeOffset? LastRunUtc => _lastRunUtc;

    public void RecordBatch(DateTimeOffset utcNow)
    {
        Interlocked.Increment(ref _batchesProcessed);
        _lastRunUtc = utcNow;
    }

    public long RecordReplay(int count) => Interlocked.Add(ref _batchesReplayed, count);
}
