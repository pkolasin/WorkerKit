# Unified Pipeline, Ordered Shutdown, and Local IPC Control

WorkerKit provides an AOT-safe, zero-external-dependency in-process pipeline and runtime worker control stack that integrates cleanly across in-memory bounded queues and durable SQL queues (`SqlWorkQueue<T>` on SQLite, PostgreSQL, and SQL Server).

## 1. Unified Pipeline (`WorkerKit.Hosting.Pipeline`)

### Bounded In-Memory Queue (`BoundedMemoryQueue<T>`)
- Implements `IBatchMessageQueue<T>` (`IBoundedMessageQueue<T>`) and `IWorkQueueWriter<T>`.
- Backpressure modes via `BoundedQueueOptions.FullMode`:
  - `Wait` (optional `EnqueueTimeout` returning `DroppedWrite` on expiry)
  - `DropNewest`
  - `DropOldest` (evicts only the oldest *unpeeked* item so pinned batches are never corrupted)
  - `DropWrite`
- **Pinned batch partial acknowledgment** (single active batch consumer; concurrent `PeekBatchAsync` throws `InvalidOperationException`):
  - `PeekBatchAsync(maxCount)` pins items at the head in FIFO order. `PeekBatchAsync(maxCount, waitTimeout, cancellationToken)` waits up to `waitTimeout` and returns an empty batch with `IsCompleted = false` on timeout without pinning anything (distinguishing timeout from a completed drained queue where `IsCompleted = true`).
  - `AcknowledgeAsync(count)` completes the first `count` items and unpins any remainder at the head.
  - `DeadLetterAsync(count, reason)` moves poison items out to `IMessageDeadLetterSink<T>` (default: bounded `InMemoryDeadLetterSink<T>`).
  - `ReleaseBatchAsync()` unpins the batch for at-least-once redelivery.

### Durable SQL Queues (`WorkerKit.Sql`)
- `SqlQueueOptions.MaxPendingItems` (default `null` = unlimited, zero overhead): atomically enforces a cap on active (`pending` + `processing`) rows inside the enqueue transaction and throws `WorkQueueFullException` when exceeded.
- `SqlWorkQueue<T>` overrides `CompleteBatchAsync` and `ReleaseBatchAsync` to execute batch completions and releases in a single database transaction.
- `WorkQueueBatch.ClaimAsync(queue, max, leaseDuration)` (plus polling wait-timeout overloads `ClaimAsync(queue, max, leaseDuration, waitTimeout, ...)`) provides the same prefix partial acknowledgment (`AcknowledgeAsync`), per-item quarantine (`FailItemAsync`), and release (`ReleaseRemainingAsync`) pattern over any `IWorkQueue<T>`.

### Fan-Out Router (`MessageRouter<T>`)
- `MessageRoute<T>` targets any `IWorkQueueWriter<T>` — `BoundedMemoryQueue<T>`, `InMemoryWorkQueue<T>`, or `SqlWorkQueue<T>`.
- Supports optional `Predicate`, `Clone` (to isolate mutable payloads across routes), and `DeliveryMode` (`Required` vs `BestEffort`).
- `WorkQueueFullException` thrown by a target maps cleanly to `MessageEnqueueResult.DroppedWrite` (`Delivered: false`).

## 2. Two-Phase Ordered Shutdown (`IWorkerShutdownCoordinator`)

Register with `services.AddWorkerPipelineShutdown(configuration)` (bound from `Workers:Shutdown`):

```json
{
  "Workers": {
    "Shutdown": {
      "InputStopTimeout": "00:00:10",
      "ShutdownDrainTimeout": "00:00:15"
    }
  }
}
```

- Override `ShutdownPhase` on any `WorkerBase` subclass (`ContinuousWorker`, `PeriodicWorker`, `ScheduledWorker`, or `QueueWorker<T>`) or configure `ShutdownPhase` (`None`, `Input`, or `Output`) in `Workers:Instances:<name>`.
- Register queues with `coordinator.RegisterQueue(boundedQueue)` or `coordinator.RegisterQueue(workQueue)`.
- Works even when `HostOptions.ServicesStopConcurrently = true`: stops `Input` workers first, calls `Complete()` on bounded queues and waits for all queues to drain, and only then cancels `Output` workers.

## 4. Runtime Control (`IWorkerController`) and Local IPC (`WorkerKit.Hosting.Ipc`)

- Every `WorkerBase` instance (`PeriodicWorker`, `ScheduledWorker`, `QueueWorker<T>`, and `ContinuousWorker`, whether static or configured via `ConfiguredWorkerHost`) auto-registers with `IWorkerController`.
- Supported actions: `RestartAsync`, `PauseAsync`, `ResumeAsync`, `StopAsync`, `StartAsync`.
- **Cooperative pause:** `PeriodicWorker`, `ScheduledWorker`, and `QueueWorker<T>` pause automatically between iterations/batches (waking immediately from interval/cron sleeps, suppressing false stale-heartbeat alerts in `WorkerHeartbeatHealthCheck` while `Paused` or `Stopped`, and refreshing heartbeat grace on `Resume`/`Start`). In `ContinuousWorker`, call `await WaitIfPausedAsync(cancellationToken)` inside `RunAsync`; `ActivityWatchdog` pauses automatically while in `WorkerState.Paused`. All four worker types support `OnPausedAsync` / `OnResumedAsync`.
- **Local IPC transport (NDJSON over source-gen `System.Text.Json`, max 1 MiB/line, redacted via `IRedactor`):**
  - **Windows:** `NamedPipeServerStream` with `PipeOptions.CurrentUserOnly` (`WorkerKit.<sha256-of-instance-dir>`).
  - **Linux / macOS:** Unix domain socket `<instance>/control.sock` with `0600` permissions and automatic stale-socket cleanup.
  - `IpcWorkerStatusReader` is the default `IWorkerStatusReader`: queries live status over IPC first and seamlessly falls back to `workers.json` when the service is stopped or IPC is disabled.
- **CLI subcommands:**
  - `workers [--json]`
  - `workers restart|pause|resume|stop|start <name> [--json]` (exit 0 on Applied/Accepted, 1 on failure, 2 when service is unreachable over IPC)
- **MCP control tools:** `workers_restart`, `workers_pause`, `workers_resume`, `workers_stop`, `workers_start` (`CommandRisk.Destructive`, requiring `confirm: true`). Hidden by default; opt in with `Ipc:ExposeControlToAgents = true` and `Mcp:AllowedRisk = Destructive`.

## Reference Sample

See [samples/IngestGateway](../samples/IngestGateway/README.md) for a complete end-to-end host combining configured TCP listeners, fan-out routing, batch partial acknowledgment, dead-lettering, two-phase shutdown drain, and local IPC control.
