namespace WorkerKit.Samples.ModularHost.Modules.Audit;

/// <summary>Lightweight in-memory audit ledger shared by the audit worker, health check, and CLI commands.</summary>
public sealed class AuditState
{
    private long _retainedEntries = 128;
    private long _purgedEntries;
    private DateTimeOffset? _lastSweepUtc;

    public long RetainedEntries => Volatile.Read(ref _retainedEntries);

    public long PurgedEntries => Volatile.Read(ref _purgedEntries);

    public DateTimeOffset? LastSweepUtc => _lastSweepUtc;

    public void RecordSweep(DateTimeOffset utcNow)
    {
        Interlocked.Increment(ref _retainedEntries);
        _lastSweepUtc = utcNow;
    }

    public long Purge(int olderThanDays)
    {
        _ = olderThanDays;
        var current = Volatile.Read(ref _retainedEntries);
        var toRemove = current / 4;
        if (toRemove > 0)
        {
            Interlocked.Add(ref _retainedEntries, -toRemove);
            Interlocked.Add(ref _purgedEntries, toRemove);
        }

        return toRemove;
    }
}
