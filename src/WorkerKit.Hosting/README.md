# WorkerKit.Hosting

WorkerKit.Hosting is a host for standalone .NET connector and worker processes that run as a console app, in Docker, as a Windows Service, or under systemd.

> **Preview:** WorkerKit is a preview release. Public APIs can still change before 1.0; see [CHANGELOG.md](https://github.com/pkolasin/WorkerKit/blob/main/CHANGELOG.md).

## Which library should I use?

| Your need | Use |
| --- | --- |
| A standalone process that collects, processes, or forwards data and must run the same way as a console app, in Docker, as a Windows Service, and under systemd, with a CLI (`run`, `check-config`, `health`, `version`), layered configuration, named instances, a single-instance lock, health probes, structured file logs, deploy scripts, and optional MCP diagnostics | **WorkerKit** |
| A background loop inside an application that you already host and deploy yourself, where you do not need the CLI, instance directories, service install scripts, or health file | **Raw `BackgroundService` / the .NET Worker Service template** (`dotnet new worker`) |
| Cron or calendar scheduling with a persistent job store, clustered schedulers, automatic retries, or a job dashboard | **Quartz.NET** or **Hangfire** (both can run inside a WorkerKit host if you need both) |
| Message-broker topologies, sagas, or distributed workflows across many services (RabbitMQ, Azure Service Bus, Kafka, ...) | **Wolverine** or **MassTransit** (WorkerKit can compose with an existing host builder through `WorkerAppBuilder.UseHostBuilder`) |

WorkerKit's queue contract is `IWorkQueue<T>` (claim, complete, release, fail) with an in-memory implementation and a durable `SqlWorkQueue<T>` in `WorkerKit.Sql`. It does not include a broker, a scheduler cluster, or a web dashboard.

## Install

```bash
dotnet add package WorkerKit.Hosting --prerelease
```

Or start from the template:

```bash
dotnet new install WorkerKit.Templates --prerelease
dotnet new workerkit-connector -n Contoso.Billing
```

## Minimal Program.cs

`Program.cs`:

```csharp
using Microsoft.Extensions.DependencyInjection;
using WorkerKit.Hosting;

var app = WorkerApp.CreateBuilder<Program>(args, options =>
{
    options.Name = "Contoso";
    options.EnvPrefix = "CONTOSO";
});
app.ConfigureHost(builder => builder.Services.AddHostedService<HeartbeatWorker>());
return await app.RunAsync();
```

`HeartbeatWorker.cs`:

```csharp
using Microsoft.Extensions.Logging;
using WorkerKit.Hosting.Workers;

public sealed class HeartbeatWorker(WorkerContext context) : PeriodicWorker(context)
{
    protected override string WorkerName => "heartbeat";

    protected override TimeSpan Interval => TimeSpan.FromMinutes(1);

    protected override Task<int> RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        Logger.LogInformation("heartbeat");
        return Task.FromResult(1);
    }
}
```

```bash
dotnet run -- run            # start the host (console, Docker, Windows Service, or systemd)
dotnet run -- check-config   # print the resolved configuration without starting workers
dotnet run -- health         # read the last health report
```

The same shape is used by the samples in the repository, for example [samples/ExampleHost/Program.cs](https://github.com/pkolasin/WorkerKit/blob/main/samples/ExampleHost/Program.cs) and the generated [template Program.cs](https://github.com/pkolasin/WorkerKit/blob/main/src/WorkerKit.Templates/content/workerkit-connector/src/Contoso.Billing.Host/Program.cs). Both are built in CI.

## What the package provides

- **Application builder:** `WorkerApp.CreateBuilder<TProgram>` records commands and `ConfigureHost` delegates and builds a host only for the command that runs. `UseHostBuilder` composes WorkerKit with a custom `IHostApplicationBuilder`. `IHostApplicationBuilder.AddWorkerKit` applies the same instance, configuration, and framework registration as `WorkerHostBuilder.Create`.
- **Workers on one base:** `PeriodicWorker`, `ScheduledWorker` (cron through `CronSchedule`), `QueueWorker<T>`, `BatchQueueWorker<T>`, and `ContinuousWorker` all inherit from `WorkerBase`, which provides identity, status reporting (`IWorkerStatusRegistry`, `IWorkerStateObserver`), runtime control, and two-phase shutdown (`ShutdownPhase`). `WorkerRestartPolicy` and `ActivityWatchdogOptions` are specific to `ContinuousWorker`.
- **Configured instances:** `AddConfiguredWorkers` and `ConfiguredWorkerHost` create any number of named `WorkerBase` instances from `Workers:Instances` without reflection. `check-config` validates them.
- **Runtime control and local IPC:** every `WorkerBase` registers with `IWorkerController` (`pause`, `resume`, `restart`, `stop`, `start`). The local IPC channel is a current-user named pipe on Windows and a `0600` Unix socket on Linux and macOS. The CLI exposes `workers` and `workers restart|pause|resume|stop|start <name>`.
- **Pipeline:** `BoundedMemoryQueue<T>` (bounded in-memory queue with backpressure and pinned-batch partial acknowledgment), `MessageRouter<T>` (fan-out to any `IWorkQueueWriter<T>`), `WorkQueueBatch<T>` (batch consumption over any `IWorkQueue<T>`), and `IWorkerShutdownCoordinator` (stop input workers, drain queues, then stop output workers).
- **Queues:** `InMemoryWorkQueue<T>` implements `IWorkQueue<T>` and `IWorkQueueWriter<T>`. `AddQueueWorker`, `AddInMemoryQueueWorker`, `AddBatchQueueWorker`, and `AddInMemoryBatchQueueWorker` register queue workers.
- **CLI:** built-in `run`, `check-config`, `health`, `modules`, `workers`, `version`, and `help`. Commands implement `IWorkerCommand` with a static `CommandSpec`, which is mapped to System.CommandLine without reflection. `--json` writes one document to standard output. Agent exposure is opt-in through `CommandSpec.ForAgents`.
- **Hosting and operations:** instance directories, single-instance lock, Windows Service and systemd integration, health checks, the loopback health endpoint and `/status`, and `health.json` / `workers.json` in the instance directory.
- **Logging and telemetry:** Microsoft.Extensions.Logging console provider, built-in compact JSON file logger (`LogFile`), and OpenTelemetry traces, metrics, and logs. Export stays off unless `OTEL_EXPORTER_OTLP_ENDPOINT` is set. Optional Serilog writers are in `WorkerKit.Logging.Serilog`.
- **HTTP:** the AOT-compatible `AddRestClient` (`WorkerRestClient`, with a source-generated `JsonSerializerContext`) and `AddWorkerHttpClient`. `AddResilientJsonClient` and `AddStreamingClient` bind options with reflection and are not for Native AOT or trimming.
- **Options:** `AddValidatedOptions` binds an arbitrary options type with reflection. A Native AOT application uses `AddBoundOptions` with the configuration binding generator and a generated `[OptionsValidator]`. `AddResilientJsonClient` and the generic `AddStreamingClient` are obsolete; see the [Native AOT guide](https://github.com/pkolasin/WorkerKit/blob/main/doc/aot.md). This package sets `IsAotCompatible`.
- **Deploy:** `dotnet publish` of a connector copies `deploy/` scripts and writes `workerkit.app.json` (opt out with `-p:WorkerKitDeployScripts=false`).

## Target frameworks

`net10.0` and `net8.0`. A project that targets `net9.0` uses the `net8.0` assets.

## Documentation

- Agent index: [llms.txt](https://github.com/pkolasin/WorkerKit/blob/main/llms.txt), full reference: [llms-full.txt](https://github.com/pkolasin/WorkerKit/blob/main/llms-full.txt)
- [README](https://github.com/pkolasin/WorkerKit/blob/main/README.md)
- [Worker hierarchy and continuous workers](https://github.com/pkolasin/WorkerKit/blob/main/doc/continuous-workers.md)
- [Pipeline, shutdown, and IPC control](https://github.com/pkolasin/WorkerKit/blob/main/doc/pipeline-and-control.md)
- [Deploy](https://github.com/pkolasin/WorkerKit/blob/main/doc/deploy.md)
- Template: [`dotnet new workerkit-connector`](https://github.com/pkolasin/WorkerKit/blob/main/src/WorkerKit.Templates/README.md) (`WorkerKit.Templates`)

Repository: https://github.com/pkolasin/WorkerKit
