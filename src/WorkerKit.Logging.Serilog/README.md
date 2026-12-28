# WorkerKit.Logging.Serilog

WorkerKit.Logging.Serilog adds optional Serilog console and rolling-file logging to a WorkerKit host. The package references `WorkerKit.Hosting`. `WorkerKit.Hosting` does not reference Serilog.

## Registration

```csharp
app.AddWorkerSerilog();
```

To register additional Serilog sinks or enrichers in code (without reflection-based configuration scanning), pass a configuration callback:

```csharp
app.AddWorkerSerilog(cfg => cfg.WriteTo.Sink(new MyCustomSink()));

app.AddWorkerSerilog((services, cfg) =>
{
    var options = services.GetRequiredService<IOptions<MySinkOptions>>().Value;
    if (!string.IsNullOrWhiteSpace(options.Endpoint))
    {
        cfg.WriteTo.Sink(services.GetRequiredService<MyCustomSink>());
    }
});
```

Matching overloads (`AddWorkerSerilog()`, `AddWorkerSerilog(Action<LoggerConfiguration>?)`, and `AddWorkerSerilog(Action<IServiceProvider, LoggerConfiguration>?)`) are also available on the `IHostApplicationBuilder` passed to `ConfigureHost`. Calling `AddWorkerSerilog` more than once on the same builder is idempotent: Serilog, the file sink, and the default console sink are registered once, and each non-null callback runs in registration order after WorkerKit's default enrichers (`FromLogContext`, `Application`, `Instance`), console/file sinks, `ReadFrom.Configuration`, and `ReadFrom.Services`.

> **Console sink note:** WorkerKit's default Serilog console sink automatically honors `ConsoleLogRouting.UseStandardError`, `IWorkerCommand.SuppressConsoleLogging`, and `IConsoleLogControl.Suppress()` (while keeping file and OTLP logging active). Any user-added console sink inside the callback must also respect `ConsoleLogRouting.UseStandardError` and `IConsoleLogControl.IsSuppressed` so non-`run` and interactive commands keep `stdout` and terminal redraws clean.

The package replaces only the console writer and the built-in file writer. OpenTelemetry log export stays owned by the host. Each log entry is exported over OTLP once. This package does not reference `Serilog.Sinks.OpenTelemetry`.

## Console, file, and configuration

When the `Serilog` configuration section is absent, the default console sink is attached. When the section is present, `MinimumLevel`, `Override`, and the configured sinks are honored. `run` writes the console to standard output. Every other command writes it to standard error, including a console sink declared in `appsettings.json`.

The rolling file follows `LogFile`. A relative `Path` is rooted at the instance directory. `Enabled` turns the file off. `Scope` `All` writes from `run`, commands, and `mcp serve`. `Run` writes only from `run`. The file is compact JSON (`RenderedCompactJsonFormatter`), rolled daily, shared across processes, retained by `RetainedFileCount`, and flushed on `FlushIntervalSeconds`. Every event carries `Application` and `Instance`.

`ILogFileLocation` points `workerkit://logs/tail` at the Serilog files. `ILogFlusher` flushes Serilog before a short command returns.

## Sample and further documentation

- Standalone reference sample (custom `ILogEventSink` + optional `Serilog.Sinks.Seq`): [samples/SerilogLogging/README.md](https://github.com/pkolasin/WorkerKit/blob/main/samples/SerilogLogging/README.md)
- Built-in pipeline, `LogFile` keys, additional sinks, and migration from a `Serilog` section: [doc/logging.md](https://github.com/pkolasin/WorkerKit/blob/main/doc/logging.md)

## Documentation

- Host package: [WorkerKit.Hosting](https://github.com/pkolasin/WorkerKit/blob/main/src/WorkerKit.Hosting/README.md)
- Agent index: [llms.txt](https://github.com/pkolasin/WorkerKit/blob/main/llms.txt), full reference: [llms-full.txt](https://github.com/pkolasin/WorkerKit/blob/main/llms-full.txt)

Repository: https://github.com/pkolasin/WorkerKit
