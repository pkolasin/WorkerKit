# Logging

Application code logs through `Microsoft.Extensions.Logging.ILogger<T>`. `WorkerKit.Hosting` owns the console provider, the built-in rolling file provider, and OpenTelemetry log export. The optional `WorkerKit.Logging.Serilog` package replaces only the console writer and the built-in file writer.

## Built-in pipeline

`WorkerApp` builds a generic host. That host already registers the Microsoft.Extensions.Logging console provider. Levels come from `Logging:LogLevel`. `run` leaves the console on standard output. Every other command, including `mcp serve`, sets `ConsoleLoggerOptions.LogToStandardErrorThreshold` to `Trace`, so standard output stays the command result or the MCP protocol.

A `Serilog` configuration section is not read by the built-in pipeline and does not produce a warning. Levels for that pipeline stay on `Logging:LogLevel`.

`check-config` prints the resolved log path and the active writer. The built-in writer is `built-in`. When file logging is off, the writer is `none`.

### Suppressing console logs for interactive commands

In an interactive terminal, `stdout` and `stderr` share the same screen buffer, so console log lines written to `stderr` corrupt live terminal UIs (such as `Spectre.Console` `AnsiConsole.Live(...)`). WorkerKit provides two ways to suppress console log output without affecting file logging (`LogFile`) or OpenTelemetry (`OTLP`) log export:

- **Runtime scope (`IConsoleLogControl.Suppress()`):** inject `IConsoleLogControl` from `WorkerKit.Hosting.Cli` and wrap only the interactive section in `using (consoleLogControl.Suppress())`. Suppression is per-host and reference-counted across threads, so background workers and `HttpClient` logs are silenced while `--once`, `--json`, startup, and shutdown logs still reach `stderr`.
- **Declarative command shortcut (`IWorkerCommand.SuppressConsoleLogging`):** override `static bool IWorkerCommand.SuppressConsoleLogging => true;` on a command to suppress console logging for the entire invocation (exposed via `ConsoleLogRouting.SuppressConsole`).

Both mechanisms work identically with the built-in Microsoft.Extensions.Logging console provider and with the default console sink in `WorkerKit.Logging.Serilog`.

### Rolling file

The provider alias is `WorkerKitFile`. It writes compact JSON (CLEF) to a daily file. With the default path `logs/worker-.json`, the current file is `worker-YYYYMMDD.json`. A relative `LogFile:Path` is rooted at the instance directory, not the content root or the process working directory, so a Windows service does not write under System32.

Each line is one JSON object:

| Field | Meaning |
| --- | --- |
| `@t` | UTC timestamp |
| `@m` | Rendered message |
| `@mt` | Message template |
| `@i` | Event id derived from the template |
| `@l` | Level, omitted when the level is Information |
| `@x` | Exception text, when present |
| `@tr`, `@sp` | Trace id and span id from `Activity.Current`, when present |
| `SourceContext` | Logger category |
| `Application` | Host application name |
| `Instance` | Instance name |
| other properties | Structured state and key/value scopes |

`run`, CLI commands, and `mcp serve` can append to the same file. The writer opens the file with shared read, write, and delete, and holds a `.lock` file only around each batch, so each line stays intact. A write error is reported once on standard error and retried. It does not stop the process.

Logging does not block the caller. Lines wait in a bounded queue. A full queue drops the new line and counts the drop. When the queue accepts another write, one warning line records how many entries were dropped.

Retention counts files that match this provider's own pattern, including size-roll parts such as `worker-YYYYMMDD_001.json`. The file currently being written is kept.

### `LogFile` keys

| Key | Default | Meaning |
| --- | --- | --- |
| `Enabled` | `true` | When `false`, the host does not write a rolling file and `workerkit://logs/tail` is omitted. |
| `Path` | `logs/worker-.json` | Rolling path. Relative paths resolve against the instance directory. |
| `RetainedFileCount` | `14` | Number of matching files to keep. Range 1 through 365. |
| `FlushIntervalSeconds` | `1` | How often the file is flushed. Range 1 through 3600. |
| `Scope` | `All` | `All` writes from `run`, commands, and `mcp serve`. `Run` writes only from `run`. The comparison ignores case. |
| `Redact` | `false` | When `true`, each line passes through `IRedactor` before it is queued. The MCP tail redacts again on read. |
| `FileSizeLimitMB` | `0` | Maximum size of one file, in megabytes. `0` disables the limit. A file that reaches the limit rolls to `_001`, `_002`, and so on. |
| `DirectorySizeLimitMB` | `0` | Maximum total size of this provider's files, in megabytes. `0` disables the limit. Oldest matching files are deleted first. The current file is kept. |
| `QueueCapacity` | `10000` | Maximum number of lines waiting to be written. Range 1 through 1000000. |

`Scope` `Run` follows `ConsoleLogRouting.UseStandardError`: a command that sends console logs to standard error does not write the file. `mcp serve` still tails files that `run` wrote.

### OpenTelemetry logs

`run` always records telemetry. A connector command records it when `EnableTelemetry` is true or the invocation passes `--telemetry`. `mcp serve` always records it. Export stays off unless `OTEL_EXPORTER_OTLP_ENDPOINT` is set.

When that endpoint is set, the host adds the OpenTelemetry logs exporter beside traces and metrics. Log export uses `OTEL_EXPORTER_OTLP_LOGS_ENDPOINT`, `OTEL_EXPORTER_OTLP_LOGS_PROTOCOL`, and `OTEL_EXPORTER_OTLP_LOGS_HEADERS` when those keys are set. Aspire sets the shared `OTEL_EXPORTER_OTLP_*` variables and `OTEL_SERVICE_NAME` for each resource. That path, and coexistence with `UseOtlpExporter`, is described in [aspire.md](aspire.md). Service-name precedence is `OTEL_SERVICE_NAME`, then `service.name` from `OTEL_RESOURCE_ATTRIBUTES`, then `Telemetry:ServiceName`, then the application name. `service.instance.id` stays the instance name. The same resource attributes are on traces, metrics, and logs.

A short command flushes traces, metrics, and logs before it returns. Host shutdown force-flushes the OpenTelemetry log provider.

### Log tail and flush

`ILogFileLocation` tells `check-config` and `workerkit://logs/tail` where the active writer stores files. The built-in provider registers one implementation. `IsEnabled` follows `LogFile:Enabled`. `Directory` is the resolved log directory. `FilePattern` matches `worker-YYYYMMDD.json` and size-roll parts for the configured path. `Writer` is `built-in`.

`workerkit://logs/tail` is listed when that location is enabled. It reads the last lines of the newest matching file and redacts the text. `Mcp:LogTailLines` defaults to 200 and is capped at 1000.

`ILogFlusher` flushes one writer. The host resolves every registration and calls `Flush` before a short command returns. The file provider also drains its queue on dispose, which covers `run` and every command when the host shuts down.

## Optional Serilog package

Install `WorkerKit.Logging.Serilog` when the connector needs custom Serilog sinks, enrichers, or an existing `Serilog` configuration section. The default host does not need this package.

```csharp
app.AddWorkerSerilog();
```

`AddWorkerSerilog` can also be called on the `IHostApplicationBuilder` passed to `ConfigureHost`. That callback runs before the built-in file provider, so registering Serilog there keeps `WorkerKitFile` out. If the built-in provider is already registered, `RemoveWorkerFileLogging` drops it.

The package replaces only the Microsoft.Extensions.Logging console provider and the built-in file provider. OpenTelemetry log export stays owned by the host. `AddSerilog` is called with `writeToProviders: true`, so the host logger provider still receives each event. Each log entry is exported over OTLP once. The package does not reference `Serilog.Sinks.OpenTelemetry`.

When the `Serilog` configuration section is absent, the package attaches the default console sink and uses Information as the minimum level. When the section is present, `MinimumLevel`, `Override`, and the configured sinks are honored. `run` writes the console to standard output. Every other command writes it to standard error, including a console sink declared in `appsettings.json`.

The rolling file follows `LogFile:Enabled`, `Path`, `RetainedFileCount`, `FlushIntervalSeconds`, and `Scope`. The file is compact JSON (`RenderedCompactJsonFormatter`), rolled daily, shared across processes, and flushed on `FlushIntervalSeconds`. Events carry `Application` and `Instance`. `check-config` prints the writer `serilog`. `ILogFileLocation` points `workerkit://logs/tail` at those files. `ILogFlusher` flushes Serilog before a short command returns.

`LogFile:Redact`, `FileSizeLimitMB`, `DirectorySizeLimitMB`, and `QueueCapacity` apply to the built-in provider. The Serilog file sink uses Serilog's own rolling, retention, and shared-write behavior.

### Adding Serilog sinks in code

Use the callback overloads on `WorkerAppBuilder` or `IHostApplicationBuilder` when you want to attach extra sinks or enrichers directly in code (AOT-friendly, with no reflection-based assembly scanning):

```csharp
app.AddWorkerSerilog(cfg => cfg.WriteTo.Sink(new MyCustomSink()));

app.AddWorkerSerilog((services, cfg) =>
{
    var seq = services.GetRequiredService<IOptions<SeqOptions>>().Value;
    if (!string.IsNullOrWhiteSpace(seq.ServerUrl))
    {
        cfg.WriteTo.Seq(seq.ServerUrl, apiKey: string.IsNullOrWhiteSpace(seq.ApiKey) ? null : seq.ApiKey);
    }
});
```

- The callback runs after WorkerKit's default enrichers (`FromLogContext`, `Application`, `Instance`), default console and rolling CLEF file sinks, `ReadFrom.Configuration`, and `ReadFrom.Services`.
- Calling `AddWorkerSerilog` more than once on the same builder is idempotent: Serilog and the default sinks are registered once, while every non-null callback runs in registration order.
- If a callback adds its own console sink, check `ConsoleLogRouting.UseStandardError` so non-`run` commands (such as `--json` commands and `mcp serve`) keep `stdout` clean.
- Use the same callback pattern to wire external or database sinks in your application project (for example `Serilog.Sinks.Seq`, `Serilog.Sinks.PostgreSQL`, `Serilog.Sinks.MSSqlServer`, or `Serilog.Sinks.SQLite`) without adding those dependencies to `WorkerKit.Logging.Serilog`.
- See [samples/SerilogLogging/README.md](../samples/SerilogLogging/README.md) for a complete standalone reference host demonstrating both a custom `ILogEventSink` and an optional Seq sink.

## Migration from a `Serilog` section

A connector that still has a `Serilog` section in `appsettings.json` has two paths.

Stay on the built-in pipeline when console logging and the rolling compact JSON file are enough:

1. Move `Serilog:MinimumLevel:Default` and `Serilog:MinimumLevel:Override` to `Logging:LogLevel`.
2. Keep `LogFile` for the rolling file.
3. Remove the `Serilog` section. The built-in host ignores it.

Install `WorkerKit.Logging.Serilog` and call `AddWorkerSerilog` when the connector still needs Serilog sinks or enrichers:

1. Add the package and call `AddWorkerSerilog` on the application builder or from `ConfigureHost`.
2. Keep the `Serilog` section for `MinimumLevel`, `Override`, and sinks.
3. Leave OpenTelemetry log export to the host. Do not add `Serilog.Sinks.OpenTelemetry`.
4. Keep `LogFile` for the rolling file path, retention, flush interval, and scope.

## Custom logging package

A replacement writer uses the public Hosting hooks. `WorkerKit.Hosting` does not grant `InternalsVisibleTo` to another production library.

1. From `ConfigureHost`, or on a builder returned by `WorkerHostBuilder`, call `RemoveWorkerFileLogging` if the built-in provider may already be registered. `ConfigureHost` runs before `AddWorkerFileLogging`, so registering `ILogFileLocation` there also keeps the built-in provider out.
2. Register your own `ILogFileLocation` so `check-config` and `workerkit://logs/tail` read the replacement files. `Writer` is the name `check-config` prints.
3. Register `ILogFlusher` so a short command flushes the replacement writer before it returns. Dispose should flush as well.
4. Read `ConsoleLogRouting.UseStandardError` for console stream and for `LogFile:Scope` `Run`. `run` leaves it false. CLI commands and `mcp serve` set it for the duration of the command.
5. Leave OpenTelemetry log export to the host. A replacement writer that also exports OTLP logs would duplicate each entry.

`AddWorkerFileLogging` is the built-in registration. A host that already has an `ILogFileLocation` skips that registration.
