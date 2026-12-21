# Portless health, MCP resources, and OTEL_SERVICE_NAME

Design for the file health report, the `health` command, opt-in MCP resources, and service-name precedence. The optional `Health:ListenUrl` listener is unchanged.

## health.json

`FileHealthCheckPublisher` is an `IHealthCheckPublisher`, registered next to the logging publisher. On each publish (`Health:PublisherPeriodSeconds`, default 60) it writes `{instance}/health.json`.

The write is a temp file in the same directory, flushed, then moved over `health.json`. Readers never see a partial document. A failed write is logged and does not throw.

The document is UTF-8 JSON:

- `status`: overall `Healthy`, `Degraded`, or `Unhealthy`
- `timestamp`: UTC instant from `TimeProvider`
- `publisherPeriodSeconds`: period in effect for that publish
- `instance`: instance name
- `version`: application version (`WorkerAppIdentity.Version`, or the host version when no identity is registered)
- `entries`: array of `{ name, status, description, duration }`, ordered by name

Descriptions go through `IRedactor.Redact`. Exception objects and health-check data dictionaries are omitted.

`Health:FileStaleMultiplier` (default 3, range 2 through 100) is the staleness factor. A file is stale when its age is greater than `publisherPeriodSeconds * FileStaleMultiplier`. The period is the value stored in the file when that field is present and positive; otherwise it is the current `Health:PublisherPeriodSeconds`. The multiplier is always the current option, so it can be tightened without waiting for another publish. A timestamp in the future is treated as age zero.

## health command

Built-in, `ReadOnly`, agent-visible, no instance lock, no telemetry. It reads `health.json` and does not run the checks itself.

| Exit | Meaning |
| --- | --- |
| 0 | Healthy or Degraded. Degraded stays 0 so a container probe does not restart a live process. This matches the combined HTTP report, which returns 200 for Degraded. |
| 1 | Unhealthy |
| 2 | `health.json` is missing |
| 3 | `health.json` is stale |
| 4 | `health.json` is unreadable |

Text mode prints the status and one line per entry. `--json` uses the existing envelope: exit 0 is `{ "ok": true, "data": ... }` with the report; any other exit is `{ "ok": false, "error": { "code": "command_failed", "message": "..." } }`. The message names the status or the reason. Dockerfiles gain a commented `HEALTHCHECK` that runs this command. The instruction stays commented so current images do not fail before the first publish.

## MCP resources

Opt-in and registered in code, not by reflection:

```csharp
app.Commands.AddMcp(mcp =>
{
    mcp.AllowedRisk = CommandRisk.ReadOnly;
    mcp.Resources.AddHealth().AddConfig().AddCommandCatalog().AddLogTail();
});
```

`Mcp:AllowedRisk` can still override the ceiling. Resource flags are not turned on by configuration. `Mcp:LogTailLines` overrides the tail length when the log resource was registered. The default is 200 and the hard cap is 1000.

| URI | Body |
| --- | --- |
| `workerkit://health` | `health.json`. Missing, stale, or unreadable is `status: Unknown`, never Healthy. |
| `workerkit://config` | Effective configuration for sections in `OptionsSectionCatalog`. An empty catalog emits the full configuration tree. Secret keys are masked with `IRedactor.Mask`. Other strings pass through `IRedactor.Redact`. |
| `workerkit://commands` | The same tool list `McpToolCatalog.Describe` writes: name, description, input schema, annotations. |
| `workerkit://logs/tail` | Last N lines of the newest file matching `ILogFileLocation.FilePattern`, redacted. Listed only when that location is enabled (`LogFile:Enabled` true by default). Otherwise it is absent from the list. An empty log directory is listed and reads as a short plain-text note. |

`Key`, `Credential`, and `Authorization` are already secret names. The key rule also treats a segment that ends in `Key` with an uppercase `K` (`AccountKey`, `LicenseKey`, `SharedKey`) as secret, still excluding identifier names such as `PrimaryKey`. `IRedactor.MarkKey` remains the explicit opt-in.

`doc/mcp-tools.json` gains a `resources` array for the resources ExampleHost registers.

## Telemetry

`service.name` is the first non-white-space value among `OTEL_SERVICE_NAME`, then `service.name` from `OTEL_RESOURCE_ATTRIBUTES`, then `Telemetry:ServiceName`, then the application name. Those keys are read from `IConfiguration`, which the generic host fills from the environment. A white-space or empty value falls through to the next source. `service.instance.id` stays the instance name.

`OTEL_RESOURCE_ATTRIBUTES` (`key=value` pairs, commas between pairs, values percent-decoded) adds attributes. `service.name` in that list is only the service-name fallback above. It does not replace `service.version`, `service.instance.id`, `host.name`, `deployment.environment.name`, or `workerkit.version`. Malformed pairs are ignored. The same attributes are on the OpenTelemetry resource for traces, metrics, and logs.

## Implementation notes

`Key`, `Credential`, and `Authorization` were already secret names. A segment whose `Key` suffix starts with an uppercase `K` (`AccountKey`, `LicenseKey`, `SharedKey`) is now secret as well. Identifier names such as `PrimaryKey` stay public. `IRedactor.MarkKey` is the explicit opt-in.

`LogFile:Enabled` defaults to true. When it is false, the built-in file provider is not added and `workerkit://logs/tail` is not listed. An empty log directory is still listed and reads as a short note. The resource asks `ILogFileLocation`, which the built-in provider registers (`Writer` is `built-in`). `WorkerKit.Logging.Serilog` registers its own location (`Writer` is `serilog`) and replaces that provider. A custom logging package can do the same through `ILogFileLocation`, `ILogFlusher`, and `RemoveWorkerFileLogging`. With `LogFile:Scope` `Run`, `mcp serve` does not write, and the tail still reads files written by `run`. Shutdown and short commands flush writers through `ILogFlusher`.

`health.json` entries are an array ordered by name. `doc/mcp-tools.json` contains the tool list and the resource list. `workerkit://commands` is the tool list only.
