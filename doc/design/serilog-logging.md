# Optional Serilog logging

Phase 1, step 5b. `WorkerKit.Logging.Serilog` is a thin, optional package on top of `WorkerKit.Hosting`. It replaces only the console writer and the built-in file writer. OpenTelemetry log export stays owned by the host, so each log entry is exported over OTLP once.

## Registration

A connector calls `AddWorkerSerilog` on `WorkerAppBuilder` or on the `IHostApplicationBuilder` passed to `ConfigureHost`. That callback runs before `AddWorkerFileLogging`. The Serilog package registers its own `ILogFileLocation`, and the built-in `WorkerKitFile` provider stays out. If the built-in provider is already registered, `RemoveWorkerFileLogging` drops it. `ConsoleLogRouting.UseStandardError` is the public read-only signal for console stream and `LogFile:Scope` `Run`.

`AddWorkerSerilog` removes the Microsoft.Extensions.Logging console provider and leaves every other `ILoggerProvider` in place. `AddSerilog` is called with `writeToProviders: true` so the host OpenTelemetry logger provider still receives each event.

## Console, file, and configuration

When the `Serilog` configuration section is absent, the package attaches the default console sink. When the section is present, `ReadFrom.Configuration` applies `MinimumLevel`, `Override`, and the configured sinks. Outside `run`, console output goes to standard error, including a console sink declared in `appsettings.json`.

The rolling file follows `LogFile`: a relative `Path` is rooted at the instance directory, `Enabled` turns the sink off, and `Scope` `Run` skips the file for commands that send console logs to standard error. The file uses `RenderedCompactJsonFormatter`, daily rolling, `shared: true`, `retainedFileCountLimit` from `LogFile:RetainedFileCount`, and `flushToDiskInterval` from `LogFile:FlushIntervalSeconds`. Events are enriched with `FromLogContext`, `Application`, and `Instance`.

`ILogFileLocation` reports the Serilog directory and file pattern so `workerkit://logs/tail` can read the files. `ILogFlusher` flushes the Serilog logger before a short command returns. Host shutdown disposes the logger.

## Out of this change

`Serilog.Sinks.OpenTelemetry` is not referenced. Workflow files are unchanged. Narrative logging docs, including the Serilog migration notes, are in [doc/logging.md](../logging.md).
