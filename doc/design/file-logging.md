# Built-in file logging

Phase 1, step 5a. `WorkerKit.Hosting` drops Serilog. Console logging is the Microsoft.Extensions.Logging console provider. Log export is the OpenTelemetry logs exporter. A built-in file provider writes the same rolling compact JSON files the host writes today. `WorkerKit.Logging.Serilog` (step 5b) and the broader docs, template, and samples pass (step 5c) are separate changes. This note is the seam those changes plug into.

## Console

The generic host already registers the console provider. Levels come from `Logging:LogLevel`. `run` leaves the provider on standard output. Every other command, including `mcp serve`, sets `ConsoleLoggerOptions.LogToStandardErrorThreshold` to `Trace` when `ConsoleLogRouting.UseStandardError` is set, so standard output stays the command result or the MCP protocol. A `Serilog` configuration section is not read and does not produce a warning.

## OpenTelemetry logs

`AddWorkerDefaults` is still the only place that turns telemetry on (`run`, a connector command with `EnableTelemetry` or `--telemetry`, and `mcp serve`). The logging provider and its OTLP exporter are added only when `OTEL_EXPORTER_OTLP_ENDPOINT` is set, beside the existing trace and metric exporters. Service-name precedence is unchanged: `OTEL_SERVICE_NAME`, then `service.name` from `OTEL_RESOURCE_ATTRIBUTES`, then `Telemetry:ServiceName`, then the application name. The shared resource keeps `service.version`, `service.instance.id`, `host.name`, `deployment.environment.name`, `workerkit.version`, and the extra resource attributes. `workerkit.version` moves from the Serilog-only attribute bag onto that shared resource, so traces and metrics gain an attribute that log export already had.

`TelemetryIdentity.ToSerilogAttributes` is removed. `ToResourceAttributes` returns the same keys for the shared resource. `TelemetryExportSuppression` is removed; the OTLP exporter already suppresses its own export spans. `TelemetryShutdown` also force-flushes `OpenTelemetry.Logs.LoggerProvider`.

## Flush

`ILogFlusher` in `WorkerKit.Hosting.Logging` is the replacement for disposing `Serilog.ILogger`. Each writer registers an implementation. `CommandHost` calls `Flush` on every registration before a short command returns. The file provider also drains its queue on dispose, which covers `run` and every command when the host shuts down.

## Where the files are

```csharp
public interface ILogFileLocation
{
    bool IsEnabled { get; }
    string Directory { get; }
    string FilePattern { get; }
    string Writer { get; }
}
```

`Writer` is `built-in` for this provider and `none` is what `check-config` prints when file logging is off. Step 5b registers its own `ILogFileLocation` (with its own `Writer` value) from the connector `ConfigureHost` callback. `WorkerHostBuilder` calls `AddWorkerFileLogging` after those callbacks and skips the built-in provider when an `ILogFileLocation` is already registered.

`workerkit://logs/tail` is listed when `ILogFileLocation.IsEnabled` is true. It reads the newest file in `Directory` whose name matches `FilePattern`. `Scope=Run` does not write from `mcp serve`, and the tail still reads files that `run` wrote. `LogFile:Enabled=false` leaves `IsEnabled` false and omits the resource. `Scope=Run` follows `ConsoleLogRouting` for now: a command that sends console logs to standard error does not write the file.

## Built-in provider

The provider alias is `WorkerKitFile`. `LogFileOptions` keeps `Enabled` (default true), `Path` (`logs/worker-.json`, rooted in the instance directory), `RetainedFileCount` (14), and `FlushIntervalSeconds` (1). New keys, with defaults: `Scope` `All` or `Run`; `Redact` false (true runs each line through `IRedactor` before enqueue; the MCP tail redacts again on read); `FileSizeLimitMB` 0 (off; otherwise `worker-YYYYMMDD_001.json`, `_002`, ...); `DirectorySizeLimitMB` 0 (off; otherwise delete the oldest own files, never the current file); `QueueCapacity` 10000.

Lines are compact JSON: `@t`, `@m`, `@mt`, `@i`, `@l` when the level is not Information, `@x`, properties, `SourceContext`, `Application`, `Instance`, and `@tr` / `@sp` from `Activity.Current`. Key/value scopes become properties. File names are `worker-YYYYMMDD.json` from the path template, rolled on the local date from `TimeProvider`.

A bounded channel uses `DropWrite`. Logging does not block the caller. Dropped entries are counted, and one warning line carries that count once the queue accepts another write. One background writer batches lines, flushes at least every `FlushIntervalSeconds`, and on dispose completes the channel, drains, flushes, and closes. Append uses `FileStream` with `FileShare.ReadWrite | FileShare.Delete`. A `.lock` file is held only around each batch so `run`, CLI commands, and `mcp serve` can append to the same file and each line stays intact. A write error is reported once on standard error and retried with backoff. It does not tear down the process.

Retention counts files that match the provider's own pattern, including `_001` parts, and deletes only those files.

## Public API

`PublicAPI.Shipped.txt` stays empty. Removed unshipped members are deleted from `PublicAPI.Unshipped.txt`: `AddWorkerSerilog`, `TelemetryExportSuppression`, and `ToSerilogAttributes`. New public members are `ILogFlusher`, `ILogFileLocation`, `AddWorkerFileLogging`, `ToResourceAttributes`, and the new `LogFileOptions` properties.

## Implementation notes

The instance directory's file provider is disposed with the host. A test process sets `DOTNET_hostBuilder__reloadConfigOnChange` to false so a host per test does not hold an inotify instance. The file lines include `@mt` as well as `@m`. The previous rendered formatter wrote `@m` and `@i` and left the template out. `@m` is the Microsoft.Extensions.Logging rendered message, so a string argument is not wrapped in extra quotes. The queue uses `BoundedChannelFullMode.Wait` with `TryWrite`, which drops the new line and returns false. `DropWrite` drops the line and returns true, so the drop could not be counted. On macOS, `FileStream.Lock` is unsupported, so the lock file is opened with `FileShare.None` there. Windows and Linux take a byte-range lock for the duration of one batch.

## Decisions

Recorded from the owner on Dec 17, 2026.

1. In step 5b, Serilog replaces only the console and file writers. OpenTelemetry log export stays owned by the host, so `service.name` precedence lives in one place.
2. `ConsoleLogRouting` remains the signal for `LogFile:Scope=Run` for now. An explicit flag will be added when an in-process host variant (ASP.NET Core) arrives.
3. Keep one drop warning per gap. It shows when loss happened.

## Out of this change

No `WorkerKit.Logging.Serilog` package. No workflow edit: Serilog is a package reference, not a workflow step. The package references and central versions go away with the host. Broader README, template, and sample rewrites wait for step 5c. This change updates only the sentences that would otherwise describe Serilog as the current file logger.
