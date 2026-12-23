# Spectre.Console Integration

WorkerKit works cleanly with [Spectre.Console](https://spectreconsole.net/) for rich terminal UI (live dashboards, tables, panels, bar charts) while keeping WorkerKit's CLI, logging, JSON, and MCP contracts intact.

## Why `Spectre.Console` — and why not `Spectre.Console.Cli`

- **Use `Spectre.Console` as a rendering library** inside an `IWorkerCommand` (for example, `samples/SpectreDashboard`).
- **Do not add `Spectre.Console.Cli`.** WorkerKit already owns the `System.CommandLine` command tree, global options (`--instance`, `--json`, `--telemetry`), `IWorkerCommand` / `CommandSpec` metadata, startup validation, and MCP tool projection. Replacing or layering a second CLI parser breaks those guarantees.
- **Keep `Spectre.Console` out of `src/WorkerKit.*`.** Production WorkerKit packages stay free of terminal UI dependencies. Reference `Spectre.Console` only in your host or sample project.

## Console Contract (stdout, stderr, JSON, MCP, and CI)

WorkerKit's `CommandPipeline` enforces strict stream separation for every `IWorkerCommand` with `OwnsStandardOutput => false`:

1. **`ILogger` always writes to `stderr`.** Background workers and command diagnostics never corrupt live terminal output or structured `stdout`.
2. **`--json` writes one valid JSON envelope to `stdout`** (`{"ok":true,"data":...}` or `{"ok":false,"error":...}`) through `ICommandOutput.WriteResult` and a source-generated `JsonSerializerContext`, with zero ANSI escape sequences.
3. **Non-interactive environments degrade automatically.** When `Console.IsOutputRedirected` is true, `NO_COLOR` is set, `TERM=dumb`, `!console.Profile.Capabilities.Interactive`, or `--once` is passed, the command skips `AnsiConsole.Live(...)` and writes a single plain-text snapshot without ANSI codes.
4. **Responsive layout.** Compact visual widgets such as `BarChart` are omitted when the console is narrower than 80 columns or shorter than 30 rows, so the live view fits standard PowerShell and Visual Studio terminals.
5. **Suppress console logging while `Live` is active.** In an interactive terminal `stdout` and `stderr` share the same screen buffer. Any log line written to `stderr` between `AnsiConsole.Live(...)` frames moves the cursor and breaks in-place redrawing, so the tables scroll instead. Inject `IConsoleLogControl` and wrap the interactive `Live` block in `using (consoleLogControl.Suppress())` (as `samples/SpectreDashboard` does, along with calling `console.Clear()` before `console.Live(...)`). Console logging is silenced across all threads — including background workers and `HttpClient` — while file logging (`LogFile`) and OpenTelemetry (`OTLP`) log export stay active. Commands that never want console logs in any mode can instead override `static bool IWorkerCommand.SuppressConsoleLogging => true;`.
6. **Clean shutdown on `Ctrl+C`.** Passing the command's `CancellationToken` into the live loop lets Spectre.Console exit `Live` cleanly (restoring the cursor), stop any in-process demo workers, and return exit code `0`.
7. **MCP stdio isolation.** Because MCP runs over `mcp serve` with `OwnsStandardOutput => true` and never invokes live terminal loops, adding `Spectre.Console` to an interactive command does not interfere with MCP tools.

## Reference Sample: `samples/SpectreDashboard`

The standalone sample registers a `dashboard` command (`EnableTelemetry => true`, `OwnsStandardOutput => false`) with two modes:

### `--mode demo` (default)

Starts two lightweight in-process `PeriodicWorker` instances (`ingest-worker` implementing `IQueuePendingSource` via `DemoQueueState`, and `sync-worker`), subscribes to `WorkerTelemetry.MeterName` (`"WorkerKit"`) with `System.Diagnostics.Metrics.MeterListener`, executes `HealthCheckService.CheckHealthAsync` + `WorkerTelemetry.RecordHealth`, and reads `IWorkerHeartbeat.Snapshot()`.

Metrics collected in-process:

- `worker.iterations`
- `worker.iteration.duration`
- `worker.items.processed`
- `worker.queue.pending`
- `worker.last_success.time`
- `worker.health.status`

### `--mode inspect`

Evaluates an external worker's `health.json` via `HealthReportFile.Evaluate` (reporting `Kind`, `Age`, `StaleAfter`, and `HealthExitCodes`: `0` Healthy/Degraded, `1` Unhealthy, `2` Missing, `3` Stale, `4` Unreadable), or queries an optional loopback HTTP/HTTPS health endpoint via `--url`.

## PowerShell Examples

```powershell
# Interactive live dashboard in demo mode (Ctrl+C to exit)
dotnet run --project samples/SpectreDashboard -- dashboard

# Single plain-text snapshot (no ANSI, CI-safe)
dotnet run --project samples/SpectreDashboard -- dashboard --once

# Structured JSON envelope on stdout (logs stay on stderr)
dotnet run --project samples/SpectreDashboard -- dashboard --once --json

# Force plain text via NO_COLOR
$env:NO_COLOR="1"
dotnet run --project samples/SpectreDashboard -- dashboard
Remove-Item Env:NO_COLOR

# Inspect an external worker's health.json
dotnet run --project samples/SpectreDashboard -- dashboard --mode inspect --once --health-file C:\path\to\health.json

# Inspect a loopback HTTP health endpoint
dotnet run --project samples/SpectreDashboard -- dashboard --mode inspect --once --url http://127.0.0.1:8080/health
```

## Deterministic Testing

Inject an `IAnsiConsole` factory via `AddSpectreDashboardSample(...)` so tests can verify redirected output, `NO_COLOR`, narrow terminals (60 columns), `--json`, `health.json` exit codes, and live cancellation without relying on an attached TTY. See `tests/WorkerKit.Spectre.Tests/SpectreDashboardTests.cs`.
