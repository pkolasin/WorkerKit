# Aspire AppHost sample

Orchestrates ExampleHost and the outbound worker under the .NET Aspire dashboard. WorkerKit does not reference Aspire. The AppHost project is the only place the Aspire packages are used.

## Prerequisites

- .NET SDK 10

Docker is not required. Both resources are project processes.

## Run

```bash
dotnet run --project samples/AspireAppHost
```

The first launch profile is HTTP, so a trusted HTTPS development certificate is not required. The console prints the dashboard URL.

## What to inspect

- **Resources.** `example-host` runs ExampleHost with `run --instance aspire-demo`. `outbound-worker` runs the outbound sample with `run --instance aspire-outbound`. Each instance directory is under the local application data folder `WorkerKit/aspire-instances`, so the hosts do not need write access to `/var/lib` or ProgramData.
- **Structured logs.** Aspire sets `OTEL_EXPORTER_OTLP_ENDPOINT` and `OTEL_EXPORTER_OTLP_PROTOCOL=http/protobuf`. `run` exports logs when that endpoint is present. ExampleHost logs the Open-Meteo heartbeat. The outbound worker logs that `outbound-queue` is disabled and does not connect to MQTT or Twilio.
- **Traces.** Filter for the built-in `WorkerKit` activity source and the sample source `WorkerKit.Samples.Vies`. Iteration spans are named `{worker} iteration`.
- **Metrics.** The `WorkerKit` meter publishes `worker.iterations`, `worker.iteration.duration`, and `worker.health.status`. `WorkerKit.Samples.Vies` publishes `vies.client.duration` after a VAT call.
- **Instances.** `service.instance.id` is `aspire-demo` or `aspire-outbound`. Aspire's `OTEL_SERVICE_NAME` is the resource name (`example-host`, `outbound-worker`). The two processes use different instance directories and different lock files.

Stop the AppHost with Ctrl+C. That stops both workers.
