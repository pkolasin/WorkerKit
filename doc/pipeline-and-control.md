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
  - `AcknowledgeAsync(count)` completes the first `count` items while keeping any remaining items pinned in the active batch (ending the batch when all pinned items have been handled).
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


## 2. Queue Consumers: `QueueWorker<T>`, `BatchQueueWorker<T>`, Idle Handling, and Multiple Consumers

### Per-Item vs. Batch Consumers
- **`QueueWorker<T>`** processes items one-by-one through a scoped `IWorkItemHandler<T>` (up to `MaxConcurrency`) over `IWorkQueue<T>`. Register with `AddQueueWorker<TWorker, TPayload, THandler>`.
- **`BatchQueueWorker<T>`** (`: PeriodicWorker, IQueueBatches`) delivers the entire claimed or pinned batch to `ProcessBatchAsync(QueueBatchContext<T> batch, CancellationToken ct)` over either `IWorkQueue<T>` or `IBatchMessageQueue<T>` — ideal for bulk writes, framed protocol sends, or prefix partial acknowledgments. Register with `AddBatchQueueWorker<TWorker, TPayload>` (or `AddInMemoryBatchQueueWorker<TWorker, TPayload>`) without needing an `IWorkItemHandler<T>`.
  - `QueueBatchContext<T>` exposes `Items`, optional `WorkItems` (IDs, attempts, partition keys, leases, and headers when backed by `IWorkQueue<T>`), and cursor-based settlement methods: `AcknowledgeAsync(count)`, `DeadLetterAsync(count, reason)`, and `ReleaseRemainingAsync(delay)`.
  - **Default settlement:** untouched items after a normal return are completed automatically; an exception retries or quarantines/dead-letters remaining items according to `MaxAttempts` / `RetryDelay` (immediately quarantining/dead-lettering on `PermanentWorkItemException`); cancellation releases remaining items. Over `IBatchMessageQueue<T>`, the worker wakes promptly on item arrival, interrupts blocking peeks immediately on `Pause`/`Stop`, and avoids hot-looping on completed empty queues or immediately re-released remainders.

### Batch Settlement Cursor Model (`QueueBatchContext<T>`)

`AcknowledgeAsync(count)` and `DeadLetterAsync(count, reason)` both advance a head cursor through the batch and leave any remaining items open for further calls or default end-of-batch settlement. `ReleaseRemainingAsync(delay)` releases every remaining item back to the queue and ends the batch. Low-level `IBatchMessageQueue<T>.AcknowledgeAsync` and `WorkQueueBatch<T>.AcknowledgeAsync` follow the same cursor semantics: acknowledging a prefix keeps the remainder pinned or leased until completed, dead-lettered/failed, or released.

```csharp
protected override async Task ProcessBatchAsync(QueueBatchContext<T> batch, CancellationToken ct)
{
    var sent = await SendPrefixAsync(batch.Items, ct); // e.g. 6 of 10 succeeded
    await batch.AcknowledgeAsync(sent, ct);            // completes items 1..6; 7..10 stay open

    if (sent == batch.Items.Count)
    {
        return; // whole batch was sent and acknowledged
    }

    if (IsMalformed(batch.Items[sent]))
    {
        await batch.DeadLetterAsync(1, "Malformed frame", ct); // quarantines/dead-letters item 7
    }

    // Release the unsent remainder (8..10) so it is retried instead of being completed on normal return.
    if (batch.RemainingCount > 0)
    {
        await batch.ReleaseRemainingAsync(TimeSpan.FromSeconds(5), ct);
    }
}
```

Starting from a batch of **10 items** (numbered 1–10):

| What `ProcessBatchAsync` does | Completed | Dead-lettered / Quarantined | Released to queue |
| --- | --- | --- | --- |
| Return without calls | 1–10 | — | — |
| `AcknowledgeAsync(6)`, then return | 1–10 (1–6 immediately, 7–10 on return) | — | — |
| `AcknowledgeAsync(6)`, `ReleaseRemainingAsync()` | 1–6 | — | 7–10 |
| `AcknowledgeAsync(6)`, `DeadLetterAsync(1, reason)`, return | 1–6, 8–10 | 7 | — |
| `DeadLetterAsync(1, reason)`, then continue & return | 2–10 | 1 | — |
| `AcknowledgeAsync(6)`, then throw transient exception | 1–6 | — (unless `MaxAttempts` reached) | 7–10 (retried with `RetryDelay`) |
| `AcknowledgeAsync(6)`, then throw `PermanentWorkItemException` | 1–6 | 7–10 | — |
| `AcknowledgeAsync(6)`, then cancelled via `ct` | 1–6 | — | 7–10 (no delay) |

- **Why this model:** acknowledged items are done and removed immediately on `IWorkQueue<T>` and `IBatchMessageQueue<T>`, released items return to the queue for redelivery, and a manual `ReleaseRemainingAsync()` alone never dead-letters items. Dead-lettering a known poisoned item immediately with `DeadLetterAsync(1, reason)` avoids returning it to the queue where it would delay detection and waste retry attempts.
- **Attempt tracking:** on `IWorkQueue<T>`, `WorkItem<T>.Attempt` is the 1-based processing attempt. Every `ClaimAsync` increments it. A successful completion, a handler failure, reaching `MaxRenewalDuration`, an expired lease, and a process crash keep that attempt counted. Returning an item that was not processed gives the attempt back: graceful shutdown (including a handler canceled midway by shutdown), items of a claimed batch that were never started, and `ReleaseRemainingAsync()` decrease `Attempt` by one, never below zero. Repeated `ReleaseRemainingAsync()` calls therefore no longer push `Attempt` toward `MaxAttempts`. `ReleaseAsync` and `ReleaseBatchAsync` still mean release for another attempt and keep the attempt counted. A failure at `Attempt >= MaxAttempts` quarantines the item. A claimed item whose `Attempt > MaxAttempts`, which happens after repeated crashes or lease expirations, is quarantined without running the handler, with a reason that says so. Requeue from quarantine resets `Attempt` to 0. Retry delay stays `RetryDelay * Attempt`. On `IBatchMessageQueue<T>`, items do not carry an `Attempt` counter; `BatchQueueWorker<T>` tracks consecutive failed batches and resets that counter to `0` whenever a batch makes progress (acknowledges or dead-letters at least one item), so acknowledging a prefix before throwing gives the remaining items a fresh retry budget up to `MaxAttempts`.
- **Idempotency:** if a downstream call may have partially succeeded before failing or being cancelled, released items will be redelivered (at-least-once), so batch handlers should remain idempotent.

### Idle Handling (`IdleTimeout` / `OnIdleAsync`)
- Both `QueueWorker<T>` and `BatchQueueWorker<T>` support optional `QueueWorkerOptions.IdleTimeout` (default `null` = disabled) and `QueueWorkerOptions.IdleMode` (`Repeat` for periodic keep-alive pings, or `OncePerIdlePeriod` for a single idle action until work arrives).
- Override `OnIdleAsync(TimeSpan idleFor, CancellationToken ct)`. Idle sleep is capped against `WorkerContext.Time` so the hook fires close to `IdleTimeout` even when `MaxIdleDelay` is larger. The hook does not fire while paused or stopped, and starting/restarting/resuming begins a fresh idle period. An exception from `OnIdleAsync` fails the iteration (degrading worker status) so subclasses can surface or recover from dropped connections.

### Multiple Consumers & Lease Renewal
- **Competing consumers (`IWorkQueue<T>`):** safe for multiple worker instances.
  - `InMemoryWorkQueue<T>` enforces lock-guarded leases in-process.
  - `SqlWorkQueue<T>` supports cross-process competing consumers (PostgreSQL `FOR UPDATE SKIP LOCKED`, SQL Server `UPDLOCK, READPAST, ROWLOCK`, and SQLite write transactions).
  - Global FIFO order is not guaranteed across competing consumers, while `PartitionKey` prevents two items with the same key from being leased concurrently (`SqlQueueOptions.EnforcePartitionKeyOrdering` is enabled by default). Delivery is at-least-once: if a lease expires before completion, another consumer may claim the item, so handlers must be idempotent.
  - **Automatic lease renewal (`QueueWorkerOptions.AutoRenewLease` & `MaxRenewalDuration`):**
    - Opt-in per worker (`AutoRenewLease = false` by default; `MaxRenewalDuration` defaults to 1 hour measured from claim). Supported by both `QueueWorker<T>` and `BatchQueueWorker<T>` over `IWorkQueue<T>`.
    - When enabled, `QueueWorkerOptionsValidator` requires `LeaseDuration >= 3s` and `MaxRenewalDuration > LeaseDuration`.
    - Every `LeaseDuration / 3`, the worker renews all unsettled items in the claimed batch via `IWorkQueue<T>.RenewLeaseBatchAsync` (including items waiting for a `MaxConcurrency` slot in `QueueWorker<T>`, and excluding already-acknowledged/dead-lettered prefixes in `BatchQueueWorker<T>`). Renewal and settlement of the same item never overlap, settlement always uses the latest `WorkItem<T>` copy, and the renewal loop is stopped and awaited before the iteration ends.
    - **Lost lease:** when renewal reports an item's lease as lost, its handler token is cancelled, the item is not settled, a warning is logged, and telemetry records outcome `lease_lost` (not treated as a handler failure; unstarted items are skipped). In `BatchQueueWorker<T>`, losing any item's lease cancels the whole batch, skips settling lost items, and immediately releases any still-held unsettled items back to the queue.
    - **Lease ids:** every `ClaimAsync` writes a unique lease id `{workerId}#{guid}` into the existing `leased_by` column and returns it as `WorkItem<T>.LeaseId`. Complete, release, unprocessed return, fail, and renew, both single and batch, succeed only when `LeaseId` and `Attempt` still match the row. A batch may mix items from different claims, and each item is checked against its own lease id. An item whose `LeaseId` is `null`, for example a copy rebuilt with the positional constructor, is treated as stale. The worker id is the part of `leased_by` before the last `#`, and `SqlQueueOptions.WorkerId` must be at most 367 characters so the lease id fits `NVARCHAR(400)`. No column, migration, or backfill is added. Custom SQL that matches `leased_by` against an exact worker id must match the prefix instead.
    - **Transient renewal errors & ambiguous renewals:** transient renewal exceptions retry with backoff using local monotonic time (`TimeProvider`) until the known lease end, then treat expired items as lost. If a renewal succeeded on the backend but the response was lost, `SqlWorkQueue<T>` retries seamlessly (fencing by `id`, `queue_name`, the lease id stored in `leased_by`, and `attempt`), while `InMemoryWorkQueue<T>` (which compares `item.LeaseUntil`) returns `null` on the stale copy and cancels the handler safely rather than risking concurrent processing.
    - **Maximum duration cap (`MaxRenewalDuration`):** once reached, processing is cancelled and settled with a non-cancelled token while the last renewal still covers settlement, treating the timeout as a normal failure (retry or quarantine per `MaxAttempts`; unstarted items in `QueueWorker<T>` are released without delay).
    - **Queue capability & heartbeat:** `IWorkQueue<T>.SupportsLeaseRenewal` defaults to `false` and is `true` for `InMemoryWorkQueue<T>` and `SqlWorkQueue<T>` (which implements bulk set-based `RenewLeaseBatchAsync` chunked by 200 items using `RETURNING` on SQLite/PostgreSQL and `OUTPUT INSERTED` on SQL Server). Enabling `AutoRenewLease` on an unsupported `IWorkQueue<T>` fails fast with `InvalidOperationException`. On `BatchQueueWorker<T>` backed by `IBatchMessageQueue<T>` (which has no leases), `AutoRenewLease` logs a warning once and is ignored so shared options do not break. While renewals succeed (up to `MaxRenewalDuration`), the worker's heartbeat stays alive without clearing prior consecutive failures.
    - **Manual consumers & handler rules:** manual consumers can call `IWorkQueue<T>.RenewLeaseAsync`, `IWorkQueue<T>.RenewLeaseBatchAsync`, or `WorkQueueBatch<T>.RenewLeaseAsync(leaseDuration, ct)` (which keeps `WorkQueueBatch<T>.Items` updated in place). When `AutoRenewLease` is enabled, handlers **must not** renew leases manually. Automatic renewal reduces duplicates on long-running work but cannot eliminate them; handlers **must remain idempotent**.
- **Single-consumer FIFO (`IBatchMessageQueue<T>` / `BoundedMemoryQueue<T>`):** intentionally supports only one active consumer to preserve strict FIFO order and partial acknowledgment. Attaching a second `BatchQueueWorker<T>` to the same `IBatchMessageQueue<T>` fails early on `StartAsync` (while allowing `Restart`/`Start` of the same worker and manual raw callers), and concurrent `PeekBatchAsync` calls throw `InvalidOperationException`. Use `MessageRouter<T>` with a separate `BoundedMemoryQueue<T>` per consumer for fan-out.

## 3. Two-Phase Ordered Shutdown (`IWorkerShutdownCoordinator`)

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

- Override `ShutdownPhase` on any `WorkerBase` subclass (`ContinuousWorker`, `PeriodicWorker`, `ScheduledWorker`, `QueueWorker<T>`, or `BatchQueueWorker<T>`) or configure `ShutdownPhase` (`None`, `Input`, or `Output`) in `Workers:Instances:<name>`.
- Register queues with `coordinator.RegisterQueue(boundedQueue)` or `coordinator.RegisterQueue(workQueue)`.
- Works even when `HostOptions.ServicesStopConcurrently = true`: stops `Input` workers first, calls `Complete()` on bounded queues and waits for all queues to drain, and only then cancels `Output` workers.

## 4. Runtime Control (`IWorkerController`) and Local IPC (`WorkerKit.Hosting.Ipc`)

- Every `WorkerBase` instance (`PeriodicWorker`, `ScheduledWorker`, `QueueWorker<T>`, `BatchQueueWorker<T>`, and `ContinuousWorker`, whether static or configured via `ConfiguredWorkerHost`) auto-registers with `IWorkerController`.
- Supported actions: `RestartAsync`, `PauseAsync`, `ResumeAsync`, `StopAsync`, `StartAsync`.
- **Cooperative pause:** `PeriodicWorker`, `ScheduledWorker`, `QueueWorker<T>`, and `BatchQueueWorker<T>` pause automatically between iterations/batches (waking immediately from interval/cron sleeps, suppressing false stale-heartbeat alerts in `WorkerHeartbeatHealthCheck` while `Paused` or `Stopped`, and refreshing heartbeat grace on `Resume`/`Start`). In `ContinuousWorker`, call `await WaitIfPausedAsync(cancellationToken)` inside `RunAsync`; `ActivityWatchdog` pauses automatically while in `WorkerState.Paused`. All five worker types support `OnPausedAsync` / `OnResumedAsync`.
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
