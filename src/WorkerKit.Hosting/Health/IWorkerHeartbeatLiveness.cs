namespace WorkerKit.Hosting.Health;

/// <summary>
/// Internal liveness extension implemented by <see cref="WorkerHeartbeatRegistry"/> so long-running
/// lease renewals can keep a worker's heartbeat alive without clearing prior consecutive failures.
/// </summary>
internal interface IWorkerHeartbeatLiveness
{
    void Touch(string workerName);

    bool TryGetLastAlive(string workerName, out DateTimeOffset lastAlive);
}
