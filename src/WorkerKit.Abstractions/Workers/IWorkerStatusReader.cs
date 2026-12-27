namespace WorkerKit.Abstractions.Workers;

/// <summary>
/// Out-of-process reader for published worker status.
/// The default implementation reads <c>workers.json</c> from the instance directory; future transports (such as local IPC) can implement this same contract.
/// </summary>
public interface IWorkerStatusReader
{
    /// <summary>Reads and evaluates the current worker status document.</summary>
    /// <param name="cancellationToken">Cancels the read operation.</param>
    /// <returns>The read outcome, parsed document when available, and corresponding exit code.</returns>
    Task<WorkerStatusReadResult> ReadAsync(CancellationToken cancellationToken = default);
}
