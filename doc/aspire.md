# Aspire

WorkerKit hosts run under [.NET Aspire](https://aspire.dev/) without an Aspire package reference. Aspire starts the process and sets the standard OpenTelemetry environment variables. The host already reads those variables.

The sample AppHost is [samples/AspireAppHost](../samples/AspireAppHost). It runs ExampleHost and the outbound worker:

```bash
dotnet run --project samples/AspireAppHost
```

.NET SDK 10 is enough. The sample does not start a container. Aspire 13.6.5 restores the dashboard and the developer control plane (DCP) as NuGet packages for the current platform (`linux-x64`, `linux-arm64`, `win-x64`, `win-arm64`, `osx-x64`, `osx-arm64`). A separate Aspire CLI install is not required for this sample. Aspire 17 marks `Aspire.AppHost.Sdk` obsolete (`ASPIRE012`) and expects the CLI bundle; this repository stays on 13.6.5 so `dotnet test` does not need that CLI. The AppHost suppresses `ASPIRE010`, which is the diagnostic for using the NuGet orchestrator packages instead of the CLI bundle.

## Zero-code integration

Add the WorkerKit executable from an AppHost. `WithArgs` is the process arguments, in the same order as the CLI:

```csharp
var builder = DistributedApplication.CreateBuilder(args);

builder.AddProject<Projects.MyWorker>("my-worker")
    .WithArgs("run", "--instance", "dev");

builder.Build().Run();
```

`run` is required so the host records telemetry. `--instance` is a recursive option and is accepted after the command. Aspire then sets, among others:

| Variable | Effect |
| --- | --- |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | Turns export on. Empty or unset keeps traces and metrics in process and does not export logs. |
| `OTEL_EXPORTER_OTLP_PROTOCOL` | `http/protobuf` (Aspire dashboard) or `grpc`. Omitted means `grpc`. |
| `OTEL_EXPORTER_OTLP_HEADERS` | Comma-separated `key=value` pairs. |
| `OTEL_SERVICE_NAME` | Resource attribute `service.name`. |

The generic host loads those variables into configuration. `AddWorkerDefaults` reads the same keys. `OTEL_EXPORTER_OTLP_LOGS_ENDPOINT`, `OTEL_EXPORTER_OTLP_LOGS_PROTOCOL`, and `OTEL_EXPORTER_OTLP_LOGS_HEADERS` override the shared values for logs when they are set. No WorkerKit package references `Aspire.*`.

`OTEL_SERVICE_NAME` wins over `service.name` in `OTEL_RESOURCE_ATTRIBUTES`, then `Telemetry:ServiceName`, then the application name. `service.instance.id` stays the WorkerKit instance name (`dev` in the snippet above), not the Aspire resource name.

On Linux the default instances root is `/var/lib/<kebab-name>`, which a normal user cannot create. The sample sets `{PREFIX}_INSTANCES_ROOT` to a directory under the local application data folder. Set the same variable, or pass `--instance-dir`, when the default root is not writable. ExampleHost's prefix is `WORKERKITEXAMPLE`. The outbound sample's product is `WorkerKitOutbound`, so its prefix is `WORKERKITOUTBOUND`.

## ServiceDefaults

Aspire's `AddServiceDefaults` calls `AddOpenTelemetry().UseOtlpExporter()` when `OTEL_EXPORTER_OTLP_ENDPOINT` is set. `UseOtlpExporter` registers one exporter for every enabled signal. A later `AddOtlpExporter` throws.

Register that pipeline before WorkerKit adds its own exporter:

```csharp
var app = WorkerApp.CreateBuilder<Program>(args);
app.ConfigureHost(builder =>
{
    builder.AddServiceDefaults();
    builder.AddMyConnector();
});
return await app.RunAsync();
```

`ConfigureHost` runs before `AddWorkerDefaults`. `AddWorkerDefaults` sees the existing `UseOtlpExporter` registration and does not add a second traces, metrics, or logs exporter. Logs, traces, and metrics still leave the process once, through the exporter Aspire registered.

Call `AddServiceDefaults` before `AddWorkerKit` when the host is built with `IHostApplicationBuilder` directly. Calling `UseOtlpExporter` after `AddWorkerDefaults` hits the exporter WorkerKit already added.

`AddActivitySource` and `AddMeter` subscribe when the tracer and meter providers are built, including when the call is after `AddWorkerDefaults`. Names registered that way are exported by whichever OTLP exporter is active: WorkerKit's, or the one from `UseOtlpExporter`. The built-in source and meter are both named `WorkerKit`. A connector source added with `AddTelemetrySource` is included the same way. The VIES sample registers `WorkerKit.Samples.Vies`.

## Instances and health

`--instance` selects the instance directory and the lock file. Two AppHost resources need two instance names. They cannot share one directory: `run` holds `{instance}/.lock`.

`run` rewrites `{instance}/health.json` on each health publish. `health` reads that file and does not open a port. Leave `Health:ListenUrl` empty and the process does not bind. Set it to an `http://127.0.0.1:<port>/` prefix, ending in `/`, only when something must probe HTTP. On Windows that prefix needs an HTTP.sys reservation unless the process is elevated. Two resources that both set `ListenUrl` need different ports. The sample leaves the listener off and uses `health.json`.

Aspire's dashboard shows the resource name from `OTEL_SERVICE_NAME` and the WorkerKit instance on `service.instance.id`. Structured logs, `WorkerKit` spans, and the `WorkerKit` meter (`worker.iterations`, `worker.iteration.duration`, `worker.health.status`) are the first things to check. Custom meters and activity sources appear under the names passed to `AddMeter` and `AddActivitySource`.
