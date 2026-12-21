# WorkerKit.Hosting

Process host for a WorkerKit connector:

- `WorkerApp.CreateBuilder<TProgram>` records commands and `ConfigureHost` delegates, and builds a host only for the command that runs
- translates `IWorkerCommand.Spec` into System.CommandLine without constructing the command, then resolves the command from DI. `WorkerCommands.Catalog` lists the same commands with their path, group, `CommandSpec`, `ValidateOptions`, `EnableTelemetry`, and an `InvokeAsync` delegate that runs the handler in a DI scope through `CommandOutputScope`. `version`, `check-config`, and `health` are in that catalog as read-only diagnostics. `run` and `help` stay on the CLI only: `run` starts the host and blocks, and `help` prints CLI text. Startup, `run`, and `check-config` reject an agent-visible command without a defined `CommandRisk`, and a read-only command that sets `SupportsDryRun`. `IsSensitive` values are masked in help, parse errors, and command output
- built-in commands `run`, `check-config`, `health`, `version`, and `help`
- recursive `--json` writes one document to standard output (`{"ok":true,"data":...}` or `{"ok":false,"error":{"code","message"}}`). `run` ignores it. Other commands send console logs to standard error. `ICommandOutput` is routed with `CommandOutputScope` so a singleton handler writes into the active call. `IRedactor` masks secret configuration in that output and in exception text
- instance directories, single-instance lock, Windows Service and systemd hooks
- Microsoft.Extensions.Logging console provider, built-in compact JSON file logger (`LogFile`, `ILogFileLocation`, `ILogFlusher`), health checks, the loopback health endpoint, and `health.json` written on each publish. `health` reads that file. `run` keeps console logs on standard output. Other commands, including `mcp serve`, send them to standard error. Optional Serilog writers are the separate `WorkerKit.Logging.Serilog` package
- OpenTelemetry traces, metrics, and logs (`ActivitySource` and `Meter` name `WorkerKit`). Log export stays owned by this host
- `PeriodicWorker`, `ScheduledWorker`, `QueueWorker`, `WorkerContext`, and `InMemoryWorkQueue<T>` (`IWorkQueue<T>` and `IWorkQueueWriter<T>`)
- `PeriodicWorker.Window` waits until `Window.NextOccurrence` before each hosted iteration. `Window.DailyAt` is a local time of day. `RunIterationAsync` does not wait. Inside a subclass the property hides the type, so store `Window.DailyAt` in a field declared with an alias
- `ScheduledWorker` waits until the next `CronSchedule` occurrence. `CronSchedule` wraps cron parsing and next-occurrence math, including daylight-saving transitions. `AddScheduledWorker` binds `Scheduled:{name}` without reflection. The hosted loop splits waits longer than 24 hours
- periodic delays use `TimeProvider` (`WorkerContext.Time`, `TimeProvider.System` unless replaced)
- `IsEnabled` (default true; `QueueWorker` reads `QueueWorkerOptions.Enabled`; `ScheduledWorker` can read `ScheduledWorkerOptions.Enabled`) stops the hosted loop: one log, no heartbeat, so health is unchanged
- `RunIterationAsync` and `RunBatchAsync` ignore `IsEnabled`, run `OnStartingAsync` once per instance, and do not sleep; `WorkerAppBuilder.BuildHost` builds the collected host without parsing a command
- `AddValidatedOptions`, `AddResilientJsonClient`, `AddStreamingClient`, `AddQueueWorker`, `AddInMemoryQueueWorker`, `AddScheduledWorker`, `AddTelemetrySource`, `AddActivitySource`, `AddMeter`, `ConfigureWorkerTracing`, `ConfigureWorkerMetrics`, `AddWorkerKit`, `AddWorkerKitInfrastructure`. `AddValidatedOptions` and the HTTP client helpers bind an arbitrary options type with reflection. A Native AOT application binds a concrete options type in the application project. This package sets `IsAotCompatible`
- `AddStreamingClient` omits the standard resilience handler so a large download is not buffered. `SendStreamingAsync` completes after the response headers (`HttpCompletionOption.ResponseHeadersRead`). `HttpClient.Timeout` is infinite. An empty `BaseAddress` leaves `HttpClient.BaseAddress` unset. `AutomaticDecompression` defaults to true
- `IHostApplicationBuilder.AddWorkerKit` applies the same instance, configuration, and framework registration as `WorkerHostBuilder.Create`. Set `WorkerHostOptions.HttpHealthListener` to false when an ASP.NET Core host maps health on Kestrel. `AddWorkerDefaults` reads activity source and meter names when the providers are built, and it skips a second OTLP exporter when one is already registered
- `dotnet publish` of a connector copies `deploy/` scripts and writes `workerkit.app.json` (opt out with `-p:WorkerKitDeployScripts=false`)

The package does not reference a sample connector. Call `ConfigureHost` (or `AddTelemetrySource`) from the application.

The command abstraction lives in `WorkerKit.Abstractions` and does not reference System.CommandLine. This package maps each spec item onto one option or argument.

Repository: https://github.com/pkolasin/WorkerKit
