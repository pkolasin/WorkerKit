# SpectreDashboard Sample

Standalone reference host demonstrating a live [Spectre.Console](https://spectreconsole.net/) CLI dashboard built as a WorkerKit `IWorkerCommand` (`dashboard`).

For architectural background and the WorkerKit console contract, see [doc/spectre.md](../../doc/spectre.md).

## Quick Start (PowerShell)

```powershell
# Live interactive dashboard with in-process demo workers (Ctrl+C to exit)
dotnet run --project samples/SpectreDashboard -- dashboard

# Single plain-text snapshot (no ANSI codes)
dotnet run --project samples/SpectreDashboard -- dashboard --once

# Single JSON envelope on stdout (ILogger output stays on stderr)
dotnet run --project samples/SpectreDashboard -- dashboard --once --json

# Auto-stop live mode after 5 seconds at 250ms refresh
dotnet run --project samples/SpectreDashboard -- dashboard --refresh-ms 250 --duration 5

# Disable ANSI colors via NO_COLOR
$env:NO_COLOR="1"
dotnet run --project samples/SpectreDashboard -- dashboard
Remove-Item Env:NO_COLOR
```

## `demo` vs `inspect` Mode

| Mode | Purpose | Data sources |
| --- | --- | --- |
| `demo` (default) | Self-contained live telemetry and health showcase | Two in-process `PeriodicWorker` instances (`ingest-worker`, `sync-worker`), `MeterListener` on `WorkerKit` meter, `HealthCheckService`, `IWorkerHeartbeat` |
| `inspect` | Monitor an external WorkerKit instance | `health.json` via `HealthReportFile.Evaluate` (default instance path or `--health-file`) or a loopback HTTP/HTTPS endpoint (`--url`) |

### Inspect Mode Examples (PowerShell)

```powershell
# Inspect a specific health.json file and check its HealthExitCodes value
dotnet run --project samples/SpectreDashboard -- dashboard --mode inspect --once --health-file .\health.json
$LASTEXITCODE

# Inspect a health.json file as JSON
dotnet run --project samples/SpectreDashboard -- dashboard --mode inspect --once --health-file .\health.json --json

# Live-watch a loopback HTTP health endpoint every 1000ms
dotnet run --project samples/SpectreDashboard -- dashboard --mode inspect --url http://127.0.0.1:8080/health --refresh-ms 1000
```

## Options

| Option | Default | Description |
| --- | --- | --- |
| `--mode <demo|inspect>` | `demo` | Selects in-process demo workers or external health inspection. |
| `--refresh-ms <int>` | `500` | Live refresh interval in milliseconds (`100`..`60000`). |
| `--once` | `false` | Captures one snapshot and exits immediately without live rendering. |
| `--duration <seconds>` | *(none)* | Automatically exits live mode after the given number of seconds. |
| `--health-file <path>` | *(instance `health.json`)* | Path to an external worker's `health.json` (`inspect` mode). |
| `--url <uri>` | *(none)* | Loopback `http://` or `https://` health endpoint URI (`inspect` mode). |
| `--json` | `false` | Built-in WorkerKit option: emits a single JSON envelope on `stdout`. |
| `--instance <name>` | `default` | Built-in WorkerKit option: selects the instance name and directory. |

## Tests

```powershell
dotnet test tests/WorkerKit.Spectre.Tests -c Release
```
