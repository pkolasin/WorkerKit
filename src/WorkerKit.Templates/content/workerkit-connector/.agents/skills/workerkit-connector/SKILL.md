---
name: workerkit-connector
description: Scaffold or extend a WorkerKit connector from the NuGet packages (WorkerKit.Hosting, WorkerKit.Abstractions, WorkerKit.Mcp, WorkerKit.Testing, WorkerKit.Sql, optional WorkerKit.Hosting.AspNetCore and WorkerKit.Soap). Use when asked to add a periodic, scheduled, queue, or continuous worker, configured worker instances, a CLI command, JSON command output, an MCP stdio server, worker status or IPC control, or a new dotnet new workerkit-connector app.
---

# WorkerKit connector

Create the app with the template package, then follow the generated `AGENTS.md`. That file has the project name, environment prefix, and target framework already substituted.

```bash
dotnet new install WorkerKit.Templates --prerelease
dotnet new workerkit-connector -n Contoso.Billing -o ../Contoso.Billing
```

`-n` is the namespace and product name (`^[A-Za-z][A-Za-z0-9]*(\.[A-Za-z][A-Za-z0-9]*)*$`). Optional: `--framework net8.0`, `--env-prefix`, `--queue`, `--docker false`, `--workerkit-version`.

Packages: Hosting (host, workers, CLI, pipeline, IPC), Abstractions (command, queue, pipeline, and control contracts), Mcp (stdio tools for commands that call `ForAgents`), Testing (tests only), Soap (WCF binding helpers only), Sql plus WorkerKit.Sql.PostgreSql, WorkerKit.Sql.Sqlite, or WorkerKit.Sql.SqlServer (optional dialects, leases, bulk copy, migrations, and the durable `SqlWorkQueue<T>`), Hosting.AspNetCore (WorkerKit inside an ASP.NET Core web host). They multi-target `net8.0` and `net10.0`. A `net9.0` app uses the `net8.0` assets. Call `AddWorkerKitPostgreSql`, `AddWorkerKitSqlite`, or `AddWorkerKitSqlServer` for `Data:Provider` `PostgreSQL`, `Sqlite`, or `SqlServer`. That value is read when the dialect is resolved. Register JSON REST clients with `AddRestClient` and a source-generated `JsonSerializerContext`, and inject `WorkerRestClient`. `AddResilientJsonClient` binds options with reflection and is not for Native AOT or trimming. A large download uses `AddStreamingClient`. That client accepts an empty `BaseAddress` and an absolute URL, and also binds options with reflection. `app.Commands.AddMcp()` adds `mcp serve`. Resources are opt-in: `mcp.Resources.AddHealth().AddConfig().AddCommandCatalog().AddLogTail().AddWorkers()`.

Rules that are easy to get wrong:

- Register commands with `app.Commands.Add<T>()` and a static `CommandSpec`. Do not reflect over options. Root names `run`, `check-config`, `health`, `modules`, `workers`, `version`, and `help` are reserved. Agent exposure is opt-in: call `CommandSpec.ForAgents` only when an agent should run the command.
- `--json` writes one JSON document to standard output. Success is `{"ok":true,"data":...}`. Failure is `{"ok":false,"error":{"code":"...","message":"..."}}`. Exit codes stay `0` and `1`, except `health`: `0` is Healthy or Degraded, `1` is Unhealthy, `2` means `health.json` is missing, `3` means it is stale, and `4` means it cannot be read. `run` accepts the flag and ignores it. Text mode stays the default.
- Write a structured result with `output.WriteResult(value, typeInfo, text: ...)`. `typeInfo` is a source-generated `JsonTypeInfo<T>` from a `JsonSerializerContext`, as in `SampleCommand`. JSON mode serializes `value` into `data` and does not reflect. Text mode writes the `text` delegate. `WriteLine` alone becomes a string `data` value.
- Commands other than `run` keep standard output for the result. Console logs go to standard error. Mask sensitive values with `IRedactor`: `Mask` for one field, `Redact` for free text, and `MarkKey` or `MarkValue` to opt a key or value in. The host uses that redactor on `--json` output and on exception text.
- All workers derive from `WorkerBase`: subclass `PeriodicWorker`, `ScheduledWorker`, `QueueWorker<T>`, `BatchQueueWorker<T>`, or `ContinuousWorker` (long-running loops with `WorkerRestartPolicy` and `ActivityWatchdogOptions`, which only `ContinuousWorker` has). Take scoped services from the iteration's `IServiceProvider`, not the constructor. Every `WorkerBase` reports status and registers with `IWorkerController`, so `workers`, `workers pause|resume|restart|stop|start <name>`, and local IPC work for all five kinds.
- For several named instances from configuration, register factories with `AddConfiguredWorkers` (the factory returns a `WorkerBase`) and list them under `Workers:Instances`. A module can list its type names in `IWorkerModule.WorkerTypes`.
- For an in-process pipeline use `BoundedMemoryQueue<T>` (single active batch consumer; `PeekBatchAsync` supports `waitTimeout`) with `MessageRouter<T>` for fan-out; for competing consumers use `InMemoryWorkQueue<T>` or `SqlWorkQueue<T>` (enable `QueueWorkerOptions.AutoRenewLease` with `MaxRenewalDuration` for long jobs, or call `WorkQueueBatch<T>.RenewLeaseAsync` / `IWorkQueue<T>.RenewLeaseBatchAsync` manually; handlers must stay idempotent and must not renew manually when `AutoRenewLease` is on). Use `QueueWorker<T>` for per-item `IWorkItemHandler<T>` processing or `BatchQueueWorker<T>` (`AddBatchQueueWorker`) for whole-batch `ProcessBatchAsync` over either `IWorkQueue<T>` or `IBatchMessageQueue<T>` (cursor-based `AcknowledgeAsync`/`DeadLetterAsync`/`ReleaseRemainingAsync`); both support `QueueWorkerOptions.IdleTimeout`/`IdleMode` with `OnIdleAsync`.
- For Native AOT, use WorkerKit.Sql with WorkerKit.Sql.PostgreSql or WorkerKit.Sql.Sqlite and register queue payloads with a source-generated `JsonTypeInfo<T>`. WorkerKit.Sql.SqlServer is not AOT-compatible. A Native AOT publish that uses SQL bulk copy currently reports IL2078 at `BulkColumn<T>.ClrType`.
- Bind options with `AddBoundOptions` and the configuration binding generator, and validate them with a generated `[OptionsValidator]`, for Native AOT. Serialize a command result with `JsonTypeInfo<T>`.
- After a command change, regenerate `doc/cli.md` and keep `CliReference.AssertUpToDate` green.
- `run` records telemetry. Export happens only when `OTEL_EXPORTER_OTLP_ENDPOINT` is set.

Index of the package docs: https://github.com/pkolasin/WorkerKit/blob/main/llms.txt (full reference: https://github.com/pkolasin/WorkerKit/blob/main/llms-full.txt)
