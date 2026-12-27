using WorkerKit.Abstractions.Queues;

namespace WorkerKit.Hosting.Pipeline;

/// <summary>
/// Coordinates two-phase ordered shutdown: stops <c>Input</c>-phase workers, completes and drains registered queues,
/// and only then stops <c>Output</c>-phase workers.
/// </summary>
public interface IWorkerShutdownCoordinator
{
    /// <summary>Current shutdown stage.</summary>
    WorkerShutdownStage Stage { get; }

    /// <summary><see langword="true"/> once all <c>Input</c>-phase workers have been stopped (or <see cref="WorkerShutdownOptions.InputStopTimeout"/> elapsed).</summary>
    bool InputsStopped { get; }

    /// <summary><see langword="true"/> when all registered queues drained to zero before <see cref="WorkerShutdownOptions.ShutdownDrainTimeout"/> elapsed.</summary>
    bool DrainCompleted { get; }

    /// <summary>Registers a bounded in-memory queue to be completed and drained during shutdown.</summary>
    /// <typeparam name="T">Payload type.</typeparam>
    /// <param name="queue">Queue to drain.</param>
    void RegisterQueue<T>(IBoundedMessageQueue<T> queue);

    /// <summary>Registers a work queue (in-memory, SQLite, PostgreSQL, or SQL Server) to be drained during shutdown.</summary>
    /// <typeparam name="T">Payload type.</typeparam>
    /// <param name="queue">Queue to drain.</param>
    void RegisterQueue<T>(IWorkQueue<T> queue);
}
