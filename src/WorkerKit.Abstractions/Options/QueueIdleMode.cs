namespace WorkerKit.Abstractions.Options;

/// <summary>
/// Controls how often <c>OnIdleAsync</c> runs when a queue remains empty for <see cref="QueueWorkerOptions.IdleTimeout"/>.
/// </summary>
public enum QueueIdleMode
{
    /// <summary>
    /// Fires once after the queue has been idle for <see cref="QueueWorkerOptions.IdleTimeout"/>
    /// and repeats every <see cref="QueueWorkerOptions.IdleTimeout"/> while the queue remains empty.
    /// </summary>
    Repeat,

    /// <summary>
    /// Fires once per idle period until a non-empty batch arrives (or the worker starts, restarts, or resumes).
    /// </summary>
    OncePerIdlePeriod,
}
