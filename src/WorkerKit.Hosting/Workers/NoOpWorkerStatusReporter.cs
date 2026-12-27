using WorkerKit.Abstractions.Workers;

namespace WorkerKit.Hosting.Workers;

internal sealed class NoOpWorkerStatusReporter : IWorkerStatusReporter
{
    public static NoOpWorkerStatusReporter Instance { get; } = new();

    private NoOpWorkerStatusReporter()
    {
    }

    public void Register(string workerName, WorkerKind kind, string? type = null) { }
    public void SetState(string workerName, WorkerState state, string? reason = null) { }
    public void ReportActivity(string workerName) { }
    public void ReportSuccess(string workerName) { }
    public void ReportFailure(string workerName, Exception exception) { }
    public void SetDetail(string workerName, string key, string? value) { }
    public void IncrementRestart(string workerName) { }
    public void Unregister(string workerName) { }
}
