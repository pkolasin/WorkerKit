# WorkerKit.Mcp

WorkerKit.Mcp adds a stdio MCP server that exposes agent-visible WorkerKit CLI commands as tools, opt-in diagnostic resources, and opt-in worker control tools. The package references WorkerKit.Hosting and the official C# MCP SDK. WorkerKit.Hosting does not reference this package. WorkerKit.Abstractions stays free of NuGet dependencies.

## Registration

```csharp
app.Commands.AddMcp(mcp =>
{
    mcp.AllowedRisk = CommandRisk.ReadOnly;
    mcp.Resources.AddHealth().AddConfig().AddCommandCatalog().AddLogTail();
});
```

`AddMcp` adds the `mcp` group and the `mcp serve` command. `mcp serve` runs one long-lived host. Each tool call uses its own DI scope and writes through `CommandOutputScope` into a per-call buffer. Protocol messages are the only bytes on standard output. Logs stay on standard error. The command records traces and metrics on every run. Export still happens only when `OTEL_EXPORTER_OTLP_ENDPOINT` is set. `--json` is ignored.

`Mcp:AllowedRisk` replaces the callback value when that key is present. The default is `ReadOnly`. A tool is listed only when its risk is defined and at or below that ceiling. `run` and `help` are never tools. A command without `ForAgents` is never a tool. `IsSensitive` parameters are omitted from the input schema. A required sensitive parameter cannot be supplied, and the call fails before the command runs.

## Tools

One `McpServerTool` per catalog entry, built from `CommandSpec` and registered with `WithTools(IEnumerable<McpServerTool>)`. The input schema comes from `Parameters` (`ValueType`, `IsRequired`, `AllowedValues`). Annotations set `readOnlyHint`, `destructiveHint`, `idempotentHint`, and `openWorldHint` explicitly.

| Risk | Hints | Exposure |
| --- | --- | --- |
| ReadOnly | `readOnlyHint` true, `destructiveHint` false | Listed by default |
| Mutating | `readOnlyHint` false, `destructiveHint` false | Listed only when the ceiling allows it |
| Destructive | `destructiveHint` true, `readOnlyHint` false | Listed only when the ceiling allows it, and a call must pass `confirm: true` |

When `SupportsDryRun` is true, the schema includes `dry_run`. That value binds to a bool option named `--dry-run` when the command declares one. Without that option, `dry_run: true` is rejected and the command is not run.

Tool names keep the command name. The MCP tool-name guidance allows ASCII letters, digits, `_`, `-`, and `.`, up to 128 characters, so `check-vat` stays `check-vat`. A grouped command joins its path with `_` (`registry_probe`) because a tool name cannot contain a space. Any other character becomes `_`.

The tool text and the structured content are the same JSON envelope `--json` writes. `data` is the command's `WriteResult<T>` JSON. A failure sets `isError` and carries `error.code` and `error.message`. `IRedactor` is applied to that JSON and to exception text. Each call is logged with the tool name, risk, outcome, and duration. Argument values are not logged.

## Resources

Resources are opt-in on the `AddMcp` callback through `mcp.Resources` (`McpResourceList`). Configuration cannot turn a resource on. Each resource read runs in its own DI scope and applies `IRedactor` where noted.

| URI | Name | MIME type | Registration | Description |
| --- | --- | --- | --- | --- |
| `workerkit://health` | `health` | `application/json` | `AddHealth()` | The latest `health.json` report (redacted). A missing, stale, or unreadable file returns status `Unknown`. |
| `workerkit://config` | `config` | `application/json` | `AddConfig()` | Effective configuration with secret values masked. Sections come from `OptionsSectionCatalog` when it has entries. |
| `workerkit://commands` | `commands` | `application/json` | `AddCommandCatalog()` | Agent-visible commands with their risk annotations and input schemas. |
| `workerkit://logs/tail` | `logs` | `text/plain` | `AddLogTail()` | The last lines of the newest log file (redacted). Omitted when file logging is disabled (`LogFile:Enabled` is false or no `ILogFileLocation` is registered). |

`Mcp:LogTailLines` replaces `McpCommandOptions.LogTailLines` when that key is present. The default is `200`, and values are clamped to `1..1000`. `McpResourceCatalog.Describe(options)` writes the registered resource list as indented JSON.

## Workers

`mcp.Resources.AddWorkers()` exposes `workerkit://workers`, the status of every `WorkerBase` worker (`PeriodicWorker`, `ScheduledWorker`, `QueueWorker<T>`, and `ContinuousWorker`). The control tools `workers_restart`, `workers_pause`, `workers_resume`, `workers_stop`, and `workers_start` call `IWorkerController` through the local IPC channel. They are `Destructive` (a call must pass `confirm: true`) and hidden by default; opt in with `Ipc:ExposeControlToAgents = true` and `Mcp:AllowedRisk = Destructive`. See [pipeline and control](https://github.com/pkolasin/WorkerKit/blob/main/doc/pipeline-and-control.md).

## Run

```powershell
dotnet run --project src/YourHost -- mcp serve
```

A client launches that command. Over SSH, the client launches `ssh` and the remote command is the published executable followed by `mcp serve`.

Streamable HTTP is not in this package. `McpToolCatalog` and `McpResourceCatalog` provide the tool and resource lists a later transport can host.

## Sample

For a complete end-to-end MCP host example — including `UseHostBuilder`, modular `ReadOnly` / `Mutating` (`dry_run`) / `Destructive` (`confirm: true`) commands, built-in resources, Cursor / Claude Desktop `mcp.json`, and an LLM agent prompt — see [samples/ModularHost/README.md](https://github.com/pkolasin/WorkerKit/blob/main/samples/ModularHost/README.md).

## Documentation

- Host package: [WorkerKit.Hosting](https://github.com/pkolasin/WorkerKit/blob/main/src/WorkerKit.Hosting/README.md)
- Agent index: [llms.txt](https://github.com/pkolasin/WorkerKit/blob/main/llms.txt), full reference: [llms-full.txt](https://github.com/pkolasin/WorkerKit/blob/main/llms-full.txt)

Repository: https://github.com/pkolasin/WorkerKit
