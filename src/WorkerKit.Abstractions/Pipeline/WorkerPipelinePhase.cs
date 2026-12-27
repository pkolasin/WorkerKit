namespace WorkerKit.Abstractions.Pipeline;

/// <summary>
/// Declares a worker's role in two-phase ordered pipeline shutdown.
/// </summary>
public enum WorkerPipelinePhase
{
    /// <summary>The worker does not participate in ordered pipeline shutdown and stops with the host default.</summary>
    None = 0,

    /// <summary>Input producer stopped first during shutdown so downstream queues can drain cleanly.</summary>
    Input = 1,

    /// <summary>Output consumer kept running while registered queues drain, then stopped after drain completes or times out.</summary>
    Output = 2,
}
