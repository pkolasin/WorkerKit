using System.Collections.Concurrent;
using WorkerKit.Abstractions.Workers;

namespace WorkerKit.Hosting.Workers;

internal interface IControllableWorker
{
    string WorkerName { get; }

    Task<WorkerControlResult> ControlAsync(WorkerControlAction action, CancellationToken cancellationToken);
}

/// <summary>
/// Default runtime controller for supervised <see cref="ContinuousWorker"/> instances (static and configured).
/// </summary>
public sealed class WorkerController : IWorkerController
{
    private readonly IWorkerStatusRegistry _statusRegistry;
    private readonly ConcurrentDictionary<string, IControllableWorker> _workers = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Creates a new worker controller backed by <paramref name="statusRegistry"/>.</summary>
    /// <param name="statusRegistry">Status registry used to distinguish unknown workers from non-controllable worker kinds.</param>
    public WorkerController(IWorkerStatusRegistry statusRegistry)
    {
        ArgumentNullException.ThrowIfNull(statusRegistry);
        _statusRegistry = statusRegistry;
    }

    /// <inheritdoc />
    public IReadOnlyCollection<string> ControllableWorkers =>
        _workers.Keys.OrderBy(static k => k, StringComparer.OrdinalIgnoreCase).ToArray();

    internal void Register(IControllableWorker worker)
    {
        ArgumentNullException.ThrowIfNull(worker);
        _workers[worker.WorkerName] = worker;
    }

    internal void Unregister(IControllableWorker worker)
    {
        ArgumentNullException.ThrowIfNull(worker);
        _workers.TryRemove(new KeyValuePair<string, IControllableWorker>(worker.WorkerName, worker));
    }

    /// <inheritdoc />
    public Task<WorkerControlResult> RestartAsync(string workerName, CancellationToken cancellationToken = default) =>
        DispatchAsync(workerName, WorkerControlAction.Restart, cancellationToken);

    /// <inheritdoc />
    public Task<WorkerControlResult> PauseAsync(string workerName, CancellationToken cancellationToken = default) =>
        DispatchAsync(workerName, WorkerControlAction.Pause, cancellationToken);

    /// <inheritdoc />
    public Task<WorkerControlResult> ResumeAsync(string workerName, CancellationToken cancellationToken = default) =>
        DispatchAsync(workerName, WorkerControlAction.Resume, cancellationToken);

    /// <inheritdoc />
    public Task<WorkerControlResult> StopAsync(string workerName, CancellationToken cancellationToken = default) =>
        DispatchAsync(workerName, WorkerControlAction.Stop, cancellationToken);

    /// <inheritdoc />
    public Task<WorkerControlResult> StartAsync(string workerName, CancellationToken cancellationToken = default) =>
        DispatchAsync(workerName, WorkerControlAction.Start, cancellationToken);

    private Task<WorkerControlResult> DispatchAsync(
        string workerName,
        WorkerControlAction action,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workerName);
        var trimmed = workerName.Trim();

        if (_workers.TryGetValue(trimmed, out var worker))
        {
            return worker.ControlAsync(action, cancellationToken);
        }

        if (_statusRegistry.TryGet(trimmed, out var snapshot))
        {
            return Task.FromResult(new WorkerControlResult(
                snapshot.Name,
                action,
                WorkerControlOutcome.NotSupported,
                snapshot.State,
                $"Worker '{snapshot.Name}' ({snapshot.Kind}) does not support runtime control."));
        }

        return Task.FromResult(new WorkerControlResult(
            trimmed,
            action,
            WorkerControlOutcome.NotFound,
            WorkerState.Stopped,
            $"Worker '{trimmed}' was not found."));
    }
}
