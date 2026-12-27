namespace WorkerKit.Hosting.Pipeline;

/// <summary>
/// Current stage of two-phase ordered pipeline shutdown managed by <see cref="IWorkerShutdownCoordinator"/>.
/// </summary>
public enum WorkerShutdownStage
{
    /// <summary>Host is running normally.</summary>
    Running = 0,

    /// <summary>Stopping input-phase workers.</summary>
    StoppingInputs = 1,

    /// <summary>Waiting for registered queues to drain.</summary>
    Draining = 2,

    /// <summary>Stopping output-phase workers.</summary>
    StoppingOutputs = 3,

    /// <summary>Ordered shutdown has completed.</summary>
    Stopped = 4,
}
