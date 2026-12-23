# WorkerKit.Hosting.AspNetCore

ASP.NET Core web host integration for WorkerKit.

## Features

- `WorkerWebHost.CreateBuilder(args)` sets `ContentRootPath = AppContext.BaseDirectory` for Windows Service and systemd deployments while preserving `ASPNETCORE_ENVIRONMENT`.
- `builder.AddWorkerKitWebHost(args)` registers WorkerKit instance resolution, configuration layering, OS integration, file logging, redaction, module catalog, `health.json` publishing, CLI commands, and optional OpenTelemetry ASP.NET Core instrumentation while keeping Kestrel in charge of HTTP health (`HttpHealthListener = false`).
- `app.RunWorkerKitAsync()` dispatches CLI commands (`version`, `help`, `check-config`, `health`, `modules`, and application commands) against the built `WebApplication` without starting Kestrel or acquiring `InstanceLock`, and runs Kestrel under `InstanceLock` for `run` (or empty args).
- `app.MapWorkerKitHealth()` maps `/health`, `/health/live`, `/health/ready`, and opt-in `/health/startup` on Kestrel with safe `SummaryOnly` default and secret redaction when detailed output is enabled.
- `IWebWorkerModule` (`AddWebModule<T>()` / `MapWebModules()`) provides modular service, CLI, and endpoint registration backed by `IWorkerModuleCatalog`.

Repository: https://github.com/pkolasin/WorkerKit
