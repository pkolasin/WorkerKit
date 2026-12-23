# WorkerKit.Mcp

Stdio MCP server for agent-visible WorkerKit commands. The package references WorkerKit.Hosting and the official C# MCP SDK. WorkerKit.Hosting does not reference this package. WorkerKit.Abstractions stays free of NuGet dependencies.

## Registration

```csharp
app.Commands.AddMcp(mcp =>
{
    mcp.AllowedRisk = CommandRisk.ReadOnly;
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

## Run

```bash
dotnet run --project src/YourHost -- mcp serve
```

A client launches that command. Over SSH, the client launches `ssh` and the remote command is the published executable followed by `mcp serve`.

Resources and Streamable HTTP are not in this package. `McpToolCatalog` is the list a later transport can host.

## Sample

For a complete end-to-end MCP host example — including `UseHostBuilder`, modular `ReadOnly` / `Mutating` (`dry_run`) / `Destructive` (`confirm: true`) commands, built-in resources, Cursor / Claude Desktop `mcp.json`, and an LLM agent prompt — see [samples/ModularHost/README.md](../../samples/ModularHost/README.md).
