# Worker Hierarchy (`WorkerBase`), Continuous Supervision, and Worker Status

All five WorkerKit worker base classes share a thin common foundation (`WorkerBase : BackgroundService`):

```text
BackgroundService
  └── WorkerBase (identity, status/observer, IWorkerController, ShutdownPhase, ConfiguredWorkerHost)
        ├── PeriodicWorker
        │     ├── QueueWorker<T>
        │     └── BatchQueueWorker<T>
        ├── ScheduledWorker
        └── ContinuousWorker (+ WorkerRestartPolicy, ActivityWatchdog)
```

`WorkerBase` provides unified worker identity, status/state-observer reporting, runtime control (`pause|resume|restart|stop|start`), two-phase pipeline shutdown (`ShutdownPhase`), and AOT-safe multi-instance configuration (`ConfiguredWorkerHost`) across all five worker kinds. `WorkerRestartPolicy` and `ActivityWatchdogOptions` remain exclusive to `ContinuousWorker`, because periodic/scheduled/queue workers already retry failed iterations on their own schedule and monitor iteration health via `IWorkerHeartbeat`.

## Overview

- **`ContinuousWorker`** (`WorkerKit.Hosting.Workers`): `WorkerBase` subclass for long-running loops (TCP listeners, serial/socket loops, stream consumers) with an isolated supervision loop. An unhandled exception in `RunAsync` transitions the worker to `Faulted` and restarts it according to `WorkerRestartPolicy` without crashing the host.
- **`WorkerRestartPolicy`**: Exponential backoff with jitter (`InitialDelay`, `MaxDelay`, `BackoffMultiplier`, `JitterRatio`), stability reset window (`ResetAfter`), restart cap (`MaxRestarts`), terminal behavior (`KeepFaulted` or `StopHost`), and permanent failure classification (`PermanentWorkerException` or `IsPermanent`).
- **`ActivityWatchdogOptions`**: Optional inactivity monitor that triggers `OnInactiveAsync`, emits `WorkerStateChangeKind.InactivityDetected`, marks the worker `Degraded` (auto-clearing on the next `ReportActivity()` / `ReportSuccess()`), and/or cancels the run token to recycle the loop.
- **`IWorkerStatusRegistry` / `IWorkerStatusReporter`**: Unified lifecycle state model (`Disabled`, `Starting`, `Running`, `Degraded`, `Faulted`, `Paused`, `Stopping`, `Stopped`) populated by `ContinuousWorker` and additively by `PeriodicWorker`, `ScheduledWorker`, `QueueWorker<T>`, and `BatchQueueWorker<T>` (keeping `IWorkerHeartbeat` unchanged).
- **`IWorkerStateObserver`**: Asynchronous push notifications delivered through a bounded background channel so slow or throwing observers never block workers. Error messages, reasons, and detail values are redacted via `IRedactor`.
- **AOT-safe Configured Multi-Instance Workers**: `WorkerTypeRegistry`, `ConfiguredWorkerHost`, and `AddConfiguredWorkers` instantiate multiple named `WorkerBase` instances (`PeriodicWorker`, `ScheduledWorker`, `QueueWorker<T>`, `BatchQueueWorker<T>`, or `ContinuousWorker`) from `Workers:Instances` without reflection and validate them in `check-config` (including optional `ShutdownPhase`). Configuring `Restart` or `Watchdog` on a non-`ContinuousWorker` logs a warning and is ignored.
- **Out-of-process Status**: `FileWorkerStatusPublisher` atomically writes `<instance>/workers.json` on the health publish cadence; `IWorkerStatusReader` (default `FileWorkerStatusReader`) backs the CLI `workers [--json]` command and the MCP `workerkit://workers` resource.

## Static Continuous Worker

```csharp
public sealed class TcpIngestWorker : ContinuousWorker
{
    public TcpIngestWorker(WorkerContext context)
        : base(context, "tcp-ingest")
    {
    }

    protected override async Task RunAsync(CancellationToken cancellationToken)
    {
        SetDetail("port", "5000");
        while (!cancellationToken.IsCancellationRequested)
        {
            await WaitForPacketAsync(cancellationToken);
            ReportSuccess();
        }
    }
}

// Registration
builder.AddContinuousWorker<TcpIngestWorker>("tcp-ingest");
```

Normal return from `RunAsync` without cancellation transitions the worker to `Stopped` without restarting. Throwing `PermanentWorkerException` (or matching `RestartPolicy.IsPermanent`) transitions the worker to `Faulted` permanently without restarting.

## Configuration-Driven Multi-Instance Workers (AOT-Safe)

Register worker type factories once using `AddConfiguredWorkers`:

```csharp
builder.AddConfiguredWorkers(types =>
{
    types.Add(
        "tcp-listener",
        ctx => new TcpListenerWorker(ctx),
        ValidateTcpConfig);
});
```

Configure any number of named instances under `Workers:Instances`:

```json
{
  "Workers": {
    "Continuous": {
      "maintenance": {
        "Enabled": true,
        "Restart": { "InitialDelay": "00:00:02", "MaxDelay": "00:01:00", "ResetAfter": "00:05:00" },
        "Watchdog": { "InactivityTimeout": "00:10:00", "Action": "MarkDegraded" }
      }
    },
    "Instances": {
      "listener-a": {
        "Type": "tcp-listener",
        "Enabled": true,
        "Restart": { "InitialDelay": "00:00:01", "MaxDelay": "00:00:30" },
        "Watchdog": { "InactivityTimeout": "00:15:00", "Action": "MarkDegradedAndRecycle" },
        "ListenAddress": "0.0.0.0",
        "Port": 5000
      },
      "listener-b": {
        "Type": "tcp-listener",
        "Enabled": false,
        "Port": 5001
      }
    }
  }
}
```

A module can list the configured worker type names it registers by implementing `IWorkerModule.WorkerTypes` or `IWebWorkerModule.WorkerTypes`. `AddModule` and `AddWebModule` copy that list into `WorkerModuleDescriptor.WorkerTypes`, and the `modules` command prints it as `Worker types:` and includes `workerTypes` in `--json` output. The line is omitted from text output when the list is null or empty.

`check-config` validates missing or unknown `Type` values, duplicate instance names (case-insensitive), collisions with statically registered continuous workers, invalid `Restart`/`Watchdog` values or unknown keys, and type-specific validator errors.

## State Observers

```csharp
builder.AddWorkerStateObserver<MyAlertObserver>();
```

Observers receive `WorkerStateChangedEvent` (`StateChanged`, `RestartScheduled`, `Restarted`, `PermanentlyFaulted`, `InactivityDetected`) asynchronously with redacted `Reason` and `Error` fields.

## Health, `/status`, CLI, ASP.NET Core, and MCP

- **Health check `worker-status`** (tags `live`, `ready`): `Running`/`Starting`/`Disabled`/`Stopping`/`Stopped` → `Healthy`; `Degraded`/`Paused` → `Degraded`; `Faulted` → `Unhealthy`.
- **Portless HTTP listener (`Health:ListenUrl`)**: serves live `/status` (200 for Healthy/Degraded, 503 for Unhealthy).
- **ASP.NET Core**: call `app.MapWorkerKitStatus()` (or set `options.MapStatus = true` in `MapWorkerKitHealth`). Defaults to `HealthDetailMode.SummaryOnly`.
- **CLI**: run `workers` or `workers --json` (exit codes: 0 Healthy/Degraded, 1 Unhealthy, 2 missing, 3 stale, 4 unreadable).
- **MCP**: opt in with `mcp.Resources.AddWorkers()` to expose `workerkit://workers`.

## PeriodicWorker startup

By default, `PeriodicWorker` runs its first iteration immediately after start. Override `RunOnStartup` and return `false` to wait one `Interval` before the first iteration in interval mode.

- The heartbeat is registered before the wait, so health checks see the worker while it waits.
- `OnStartingAsync` still runs at the first iteration.
- A pause during the wait does not move the deadline. After resume, the worker waits only for the remaining time.
- A restart waits one interval again.
- When `Window` is set, `RunOnStartup` is ignored, because the window already waits for its next occurrence.
- `RunIterationAsync` ignores `RunOnStartup` and runs immediately.
- `QueueWorker<T>` and `BatchQueueWorker<T>` inherit the setting. The default `true` keeps the immediate first claim.

## Related

- [Unified Pipeline, Ordered Shutdown, and Local IPC Control](pipeline-and-control.md)
