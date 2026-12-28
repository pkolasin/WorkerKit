# WorkerKit.Hosting.AspNetCore

WorkerKit.Hosting.AspNetCore adds WorkerKit instance resolution, configuration, CLI commands, health, and modules to an ASP.NET Core web application while Kestrel keeps serving HTTP.

## Features

- `WorkerWebHost.CreateBuilder(args)` sets `ContentRootPath = AppContext.BaseDirectory` for Windows Service and systemd deployments while preserving `ASPNETCORE_ENVIRONMENT`.
- `builder.AddWorkerKitWebHost(args)` registers WorkerKit instance resolution, configuration layering, OS integration, file logging, redaction, module catalog, `health.json` publishing, CLI commands, and optional OpenTelemetry ASP.NET Core instrumentation while keeping Kestrel in charge of HTTP health (`HttpHealthListener = false`).
- `app.RunWorkerKitAsync()` dispatches CLI commands (`version`, `help`, `check-config`, `health`, `modules`, `workers`, and application commands) against the built `WebApplication` without starting Kestrel or acquiring `InstanceLock`, and runs Kestrel under `InstanceLock` for `run` (or empty args).
- `app.MapWorkerKitHealth()` maps `/health`, `/health/live`, `/health/ready`, and opt-in `/health/startup` on Kestrel with safe `SummaryOnly` default and secret redaction when detailed output is enabled. `app.MapWorkerKitStatus()` maps `/status` with the state of every `WorkerBase` worker.
- `IWebWorkerModule` (`AddWebModule<T>()` / `MapWebModules()`) provides modular service, CLI, and endpoint registration backed by `IWorkerModuleCatalog`.
- Workers registered in the web host are `WorkerBase` subclasses (`PeriodicWorker`, `ScheduledWorker`, `QueueWorker<T>`, `ContinuousWorker`) and share status reporting and `IWorkerController` control.

## Documentation

- Host package: [WorkerKit.Hosting](https://github.com/pkolasin/WorkerKit/blob/main/src/WorkerKit.Hosting/README.md)
- Agent index: [llms.txt](https://github.com/pkolasin/WorkerKit/blob/main/llms.txt), full reference: [llms-full.txt](https://github.com/pkolasin/WorkerKit/blob/main/llms-full.txt)

Repository: https://github.com/pkolasin/WorkerKit
