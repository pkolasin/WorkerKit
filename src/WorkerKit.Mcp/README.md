# WorkerKit.Mcp

Stdio MCP server for agent-visible WorkerKit commands. Hosting does not reference this package. `WorkerKit.Abstractions` stays free of NuGet dependencies.

## Registration

```csharp
app.Commands.AddMcp(mcp =>
{
    mcp.AllowedRisk = CommandRisk.ReadOnly;
});
```

`AddMcp` adds the `mcp` group and the `mcp serve` command. `mcp serve` runs one long-lived host. Each tool call uses its own DI scope and writes through `CommandOutputScope` into a per-call buffer. Protocol messages are the only bytes on standard output. Logs stay on standard error. The command always records traces and metrics; export still happens only when `OTEL_EXPORTER_OTLP_ENDPOINT` is set.

`Mcp:AllowedRisk` in configuration overrides the callback when the key is present. The default is `ReadOnly`. A tool is listed only when its risk is at or below that ceiling. `run` and `help` are never tools. A command without `ForAgents` is never a tool. `IsSensitive` parameters are omitted from the input schema.

## Tools

One `McpServerTool` per catalog entry, built from `CommandSpec` and registered with `WithTools(IEnumerable<McpServerTool>)`. The input schema comes from `Parameters` (`ValueType`, `IsRequired`, `AllowedValues`). Annotations set `readOnlyHint`, `destructiveHint`, `idempotentHint`, and `openWorldHint` explicitly.

| Risk | Hints | Exposure |
| --- | --- | --- |
| ReadOnly | `readOnlyHint` true, `destructiveHint` false | Listed by default |
| Mutating | `readOnlyHint` false, `destructiveHint` false | Listed only when the ceiling allows it |
| Destructive | `destructiveHint` true, `readOnlyHint` false | Listed only when the ceiling allows it, and a call must pass `confirm: true` |

When `SupportsDryRun` is true, the schema includes `dry_run`. That value binds to a bool option named `--dry-run` when the command declares one.

Tool names keep the command name. The MCP tool-name guidance allows ASCII letters, digits, `_`, `-`, and `.`, so `check-vat` stays `check-vat`. A grouped command joins its path with `_` (`registry_probe`) because a tool name cannot contain a space. Any other character becomes `_`.

`WriteResult<T>` JSON is the tool's text content and its structured content. A failure is `isError` with the envelope `error.code` and `error.message`. `IRedactor` is applied to output and exception text. Each call is logged with the tool name, risk, outcome, and duration. Argument values are not logged.

Resources, `health`, and Streamable HTTP are not part of this package. `McpToolCatalog` is the list a later transport can reuse.
