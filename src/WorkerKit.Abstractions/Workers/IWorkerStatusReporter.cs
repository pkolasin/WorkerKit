namespace WorkerKit.Abstractions.Workers;

/// <summary>
/// Write-side sink used by workers and supervisors to report lifecycle transitions, activity, failures, and diagnostic details.
/// </summary>
public interface IWorkerStatusReporter
{
    /// <summary>Registers <paramref name="workerName"/> with its execution kind and optional configured type.</summary>
    /// <param name="workerName">Unique worker name.</param>
    /// <param name="kind">Execution model of the worker.</param>
    /// <param name="type">Configured worker type name, or <see langword="null"/> for static workers.</param>
    void Register(string workerName, WorkerKind kind, string? type = null);

    /// <summary>Transitions <paramref name="workerName"/> to <paramref name="state"/>.</summary>
    /// <param name="workerName">Worker name.</param>
    /// <param name="state">New lifecycle state.</param>
    /// <param name="reason">Optional human-readable reason for the transition.</param>
    void SetState(string workerName, WorkerState state, string? reason = null);

    /// <summary>Records that <paramref name="workerName"/> performed activity.</summary>
    /// <param name="workerName">Worker name.</param>
    void ReportActivity(string workerName);

    /// <summary>Records a successful operation for <paramref name="workerName"/> and clears consecutive failures.</summary>
    /// <param name="workerName">Worker name.</param>
    void ReportSuccess(string workerName);

    /// <summary>Records a failure for <paramref name="workerName"/>.</summary>
    /// <param name="workerName">Worker name.</param>
    /// <param name="exception">Exception that caused the failure.</param>
    void ReportFailure(string workerName, Exception exception);

    /// <summary>Sets or removes a diagnostic detail entry for <paramref name="workerName"/>.</summary>
    /// <param name="workerName">Worker name.</param>
    /// <param name="key">Detail key.</param>
    /// <param name="value">Detail value, or <see langword="null"/> to remove <paramref name="key"/>.</param>
    void SetDetail(string workerName, string key, string? value);

    /// <summary>Increments the supervised restart counter for <paramref name="workerName"/>.</summary>
    /// <param name="workerName">Worker name.</param>
    void IncrementRestart(string workerName);

    /// <summary>Removes <paramref name="workerName"/> from the registry.</summary>
    /// <param name="workerName">Worker name.</param>
    void Unregister(string workerName);
}
