using System.Diagnostics.CodeAnalysis;

namespace WorkerKit.Abstractions.Workers;

/// <summary>
/// Read-only view of the current lifecycle state of every registered worker in the host.
/// </summary>
public interface IWorkerStatusRegistry
{
    /// <summary>Returns a point-in-time snapshot of all registered workers, ordered by name.</summary>
    /// <returns>One <see cref="WorkerStatusSnapshot"/> per registered worker.</returns>
    IReadOnlyList<WorkerStatusSnapshot> Snapshot();

    /// <summary>Looks up the current snapshot for <paramref name="workerName"/>.</summary>
    /// <param name="workerName">Worker name to look up.</param>
    /// <param name="snapshot">When this method returns <see langword="true"/>, contains the worker snapshot.</param>
    /// <returns><see langword="true"/> when the worker is registered; otherwise <see langword="false"/>.</returns>
    bool TryGet(string workerName, [NotNullWhen(true)] out WorkerStatusSnapshot? snapshot);
}
