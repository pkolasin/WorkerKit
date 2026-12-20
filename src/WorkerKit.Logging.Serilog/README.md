# WorkerKit.Logging.Serilog

Optional Serilog console and rolling-file logging for a WorkerKit host. The package references WorkerKit.Hosting. WorkerKit.Hosting does not reference Serilog.

## Registration

```csharp
app.AddWorkerSerilog();
```

`AddWorkerSerilog` can also be called on the `IHostApplicationBuilder` passed to `ConfigureHost`. That callback runs before the built-in file provider, so registering Serilog there keeps `WorkerKitFile` out.

The package replaces only the console writer and the built-in file writer. OpenTelemetry log export stays owned by the host. Each log entry is exported over OTLP once. This package does not reference `Serilog.Sinks.OpenTelemetry`.

## Console, file, and configuration

When the `Serilog` configuration section is absent, the default console sink is attached. When the section is present, `MinimumLevel`, `Override`, and the configured sinks are honored. `run` writes the console to standard output. Every other command writes it to standard error, including a console sink declared in `appsettings.json`.

The rolling file follows `LogFile`. A relative `Path` is rooted at the instance directory. `Enabled` turns the file off. `Scope` `All` writes from `run`, commands, and `mcp serve`. `Run` writes only from `run`. The file is compact JSON (`RenderedCompactJsonFormatter`), rolled daily, shared across processes, retained by `RetainedFileCount`, and flushed on `FlushIntervalSeconds`. Every event carries `Application` and `Instance`.

`ILogFileLocation` points `workerkit://logs/tail` at the Serilog files. `ILogFlusher` flushes Serilog before a short command returns.

The built-in pipeline, `LogFile` keys, and the migration from a `Serilog` section are in [doc/logging.md](../../doc/logging.md).

Repository: https://github.com/pkolasin/WorkerKit
