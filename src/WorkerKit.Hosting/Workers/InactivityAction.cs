namespace WorkerKit.Hosting.Workers;

/// <summary>Action taken by the activity watchdog when a <see cref="ContinuousWorker"/> reports no activity past its timeout.</summary>
public enum InactivityAction
{
    /// <summary>Transition the worker to <see cref="WorkerKit.Abstractions.Workers.WorkerState.Degraded"/> until activity resumes.</summary>
    MarkDegraded,

    /// <summary>Cancel the current run token and restart the worker loop under its restart policy.</summary>
    Recycle,

    /// <summary>Transition the worker to <see cref="WorkerKit.Abstractions.Workers.WorkerState.Degraded"/> and cancel/restart the worker loop.</summary>
    MarkDegradedAndRecycle,
}
