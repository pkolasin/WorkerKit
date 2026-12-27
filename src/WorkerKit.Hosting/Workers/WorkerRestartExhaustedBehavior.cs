namespace WorkerKit.Hosting.Workers;

/// <summary>Action taken by <see cref="ContinuousWorker"/> when restarts are exhausted or a permanent failure occurs.</summary>
public enum WorkerRestartExhaustedBehavior
{
    /// <summary>Keep the worker in <see cref="WorkerKit.Abstractions.Workers.WorkerState.Faulted"/> and leave the host running.</summary>
    KeepFaulted,

    /// <summary>Request a graceful host shutdown via <see cref="IHostApplicationLifetime.StopApplication"/>.</summary>
    StopHost,
}
