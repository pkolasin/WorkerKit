---
name: workerkit-connector
description: Scaffold or extend a WorkerKit connector from the NuGet packages (WorkerKit.Hosting, WorkerKit.Abstractions, WorkerKit.Mcp, WorkerKit.Testing, optional WorkerKit.Soap). Use when asked to add a periodic worker, a queue worker, a CLI command, JSON command output, an MCP stdio server, or a new dotnet new workerkit-connector app.
---

# WorkerKit connector

Create the app with the template package, then follow the generated `AGENTS.md`. That file has the project name, environment prefix, and target framework already substituted.

```bash
dotnet new install WorkerKit.Templates
dotnet new workerkit-connector -n Contoso.Billing -o ../Contoso.Billing
```

`-n` is the namespace and product name (`^[A-Za-z][A-Za-z0-9]*(\.[A-Za-z][A-Za-z0-9]*)*$`). Optional: `--framework net8.0`, `--env-prefix`, `--queue`, `--docker false`, `--workerkit-version`.

Packages: Hosting (host, workers, CLI), Abstractions (command and queue contracts), Mcp (stdio tools for commands that call `ForAgents`), Testing (tests only), Soap (WCF binding helpers only), Sql plus WorkerKit.Sql.PostgreSql, WorkerKit.Sql.Sqlite, or WorkerKit.Sql.SqlServer (optional dialects, leases, bulk copy, and migrations). They multi-target `net8.0` and `net10.0`. A `net9.0` app uses the `net8.0` assets. Call `AddWorkerKitPostgreSql`, `AddWorkerKitSqlite`, or `AddWorkerKitSqlServer` for `Data:Provider` `PostgreSQL`, `Sqlite`, or `SqlServer`. That value is read when the dialect is resolved. A large download uses `AddStreamingClient`. That client accepts an empty `BaseAddress` and an absolute URL. `app.Commands.AddMcp()` adds `mcp serve`. Resources are opt-in: `mcp.Resources.AddHealth().AddConfig().AddCommandCatalog().AddLogTail()`.

Rules that are easy to get wrong:

- Register commands with `app.Commands.Add<T>()` and a static `CommandSpec`. Do not reflect over options. Root names `run`, `check-config`, `health`, `version`, and `help` are reserved. Agent exposure is opt-in: call `CommandSpec.ForAgents` only when an agent should run the command.
- `--json` writes one JSON document to standard output. Success is `{"ok":true,"data":...}`. Failure is `{"ok":false,"error":{"code":"...","message":"..."}}`. Exit codes stay `0` and `1`, except `health`: `0` is Healthy or Degraded, `1` is Unhealthy, `2` means `health.json` is missing, `3` means it is stale, and `4` means it cannot be read. `run` accepts the flag and ignores it. Text mode stays the default.
- Write a structured result with `output.WriteResult(value, typeInfo, text: ...)`. `typeInfo` is a source-generated `JsonTypeInfo<T>` from a `JsonSerializerContext`, as in `SampleCommand`. JSON mode serializes `value` into `data` and does not reflect. Text mode writes the `text` delegate. `WriteLine` alone becomes a string `data` value.
- Commands other than `run` keep standard output for the result. Console logs go to standard error. Mask sensitive values with `IRedactor`: `Mask` for one field, `Redact` for free text, and `MarkKey` or `MarkValue` to opt a key or value in. The host uses that redactor on `--json` output and on exception text.
- Subclass `PeriodicWorker`, `ScheduledWorker`, or `QueueWorker<T>`. Take scoped services from the iteration's `IServiceProvider`, not the constructor.
- Bind a concrete options type by hand for Native AOT. Serialize a command result with `JsonTypeInfo<T>`.
- After a command change, regenerate `doc/cli.md` and keep `CliReference.AssertUpToDate` green.
- `run` records telemetry. Export happens only when `OTEL_EXPORTER_OTLP_ENDPOINT` is set.

Index of the package docs: https://github.com/pkolasin/WorkerKit/blob/main/llms.txt
