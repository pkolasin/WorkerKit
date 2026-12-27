namespace WorkerKit.Abstractions.Workers;

/// <summary>
/// Issues runtime lifecycle control commands (restart, pause, resume, stop, start) to supervised workers.
/// </summary>
public interface IWorkerController
{
    /// <summary>Names of workers currently registered for runtime control.</summary>
    IReadOnlyCollection<string> ControllableWorkers { get; }

    /// <summary>Restarts the named worker immediately without waiting for restart backoff.</summary>
    /// <param name="workerName">Registered worker name.</param>
    /// <param name="cancellationToken">Token the caller can use to cancel waiting for the restart.</param>
    /// <returns>The control outcome and resulting worker state.</returns>
    Task<WorkerControlResult> RestartAsync(string workerName, CancellationToken cancellationToken = default);

    /// <summary>Requests the named worker to pause cooperatively.</summary>
    /// <param name="workerName">Registered worker name.</param>
    /// <param name="cancellationToken">Token the caller can use to cancel waiting for the pause.</param>
    /// <returns>The control outcome and resulting worker state.</returns>
    Task<WorkerControlResult> PauseAsync(string workerName, CancellationToken cancellationToken = default);

    /// <summary>Resumes the named paused worker.</summary>
    /// <param name="workerName">Registered worker name.</param>
    /// <param name="cancellationToken">Token the caller can use to cancel waiting for the resume.</param>
    /// <returns>The control outcome and resulting worker state.</returns>
    Task<WorkerControlResult> ResumeAsync(string workerName, CancellationToken cancellationToken = default);

    /// <summary>Stops the named worker while keeping it registered so it can be started again later.</summary>
    /// <param name="workerName">Registered worker name.</param>
    /// <param name="cancellationToken">Token the caller can use to cancel waiting for the stop.</param>
    /// <returns>The control outcome and resulting worker state.</returns>
    Task<WorkerControlResult> StopAsync(string workerName, CancellationToken cancellationToken = default);

    /// <summary>Starts the named stopped or faulted worker.</summary>
    /// <param name="workerName">Registered worker name.</param>
    /// <param name="cancellationToken">Token the caller can use to cancel waiting for the start.</param>
    /// <returns>The control outcome and resulting worker state.</returns>
    Task<WorkerControlResult> StartAsync(string workerName, CancellationToken cancellationToken = default);
}
