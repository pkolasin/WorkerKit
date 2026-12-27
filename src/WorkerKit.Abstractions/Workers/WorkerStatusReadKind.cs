namespace WorkerKit.Abstractions.Workers;

/// <summary>Outcome of reading a published worker status document via <see cref="IWorkerStatusReader"/>.</summary>
public enum WorkerStatusReadKind
{
    /// <summary>The status document was read and is within the staleness threshold.</summary>
    Fresh,

    /// <summary>No status source was found (for example, <c>workers.json</c> does not exist yet).</summary>
    Missing,

    /// <summary>The status document was read, but its timestamp is older than the staleness threshold.</summary>
    Stale,

    /// <summary>The status source could not be read or contained invalid data.</summary>
    Unreadable,
}
