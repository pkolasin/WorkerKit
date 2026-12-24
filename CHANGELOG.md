# Changelog

All notable changes to WorkerKit are documented in this file.
The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/). Versions follow [SemVer](https://semver.org/); preview releases may contain breaking changes.

## [0.3.0-preview] - 2026-12-24

### Added

- **New NuGet package `WorkerKit.Hosting.AspNetCore`** (`net8.0` and `net10.0`), bringing the total to 12 packages. `WorkerWebHost.CreateBuilder(args)` and `builder.AddWorkerKitWebHost(args)` wire WorkerKit into an ASP.NET Core application, and `app.RunWorkerKitAsync()` runs the WorkerKit CLI (`run`, `check-config`, `health`, `modules`, `version`, `help`, and application commands) before Kestrel or serves HTTP under the instance lock for `run`. See [doc/aspnetcore.md](doc/aspnetcore.md).
- **Kestrel health endpoints:** `app.MapWorkerKitHealth()` maps `/health`, `/health/live`, and `/health/ready` (plus opt-in `/health/startup`), with `SummaryOnly` as the default detail mode and secret redaction when details are enabled.
- **Web modules:** `IWebWorkerModule` with `AddWebModule` / `AddWebModule<T>()` and `MapWebModules()`, backed by the module catalog.
- **ASP.NET Core telemetry:** OpenTelemetry ASP.NET Core instrumentation, enabled by default (`EnableTelemetry = true`) and filtering out `/health*` requests. Export still depends on `OTEL_EXPORTER_OTLP_ENDPOINT`.
- **Early `version` and `health`:** `WorkerWebHost.TryRunEarlyCommandAsync(args, identity)` answers `version`, `--version`, and `health` before `builder.Build()`, without creating a host, starting Kestrel, or creating instance directories. This suits a container `HEALTHCHECK` even when certificates or a database are not configured.
- **`WebApplicationFactory<TEntryPoint>` support** for integration tests: the `HostAbortedException` used by the factory propagates out of `RunWorkerKitAsync()` without disposing the application, startup failures (including `ValidateOnStart()` validation) propagate as the original exception on `TestServer`, ASP.NET Core host switches (`--environment`, `--contentRoot`, `--applicationName`) are accepted case-insensitively, configuration overrides such as `--Section:Key=value` and `UseSetting(...)` settings are accepted on the root command and `run`, an explicit `--contentRoot`, `ASPNETCORE_CONTENTROOT`, or `DOTNET_CONTENTROOT` is respected, and hosts on `TestServer` do not take the instance lock.
- **CLI commands can inspect mapped endpoints:** for commands other than `run`, `version`, and `help`, `RunWorkerKitAsync` attaches the endpoints of the `WebApplication` to `EndpointDataSource`, so a command can list routes or export OpenAPI without binding a port.
- **Module registry:** `WorkerModuleDescriptor`, `IWorkerModuleCatalog`, and `IWorkerModule` (with optional `Version`, `CommandGroups`, and `HealthCheckPrefixes`), registered with `RegisterModule`, `AddModule<T>()`, or `RegisterWorkerModule`.
- **Built-in `modules` command** lists the registered modules, with `--json` output.
- **Additive command groups:** `WorkerCommands.AddGroup` and `WorkerCommandGroup.AddGroup` merge a repeated group name into the existing group instead of failing.
- **`HealthResponses.Serialize` overload** with an optional redactor and `includeDetails`.
- **Samples and docs:** new `samples/AspNetCoreHost` and [doc/aspnetcore.md](doc/aspnetcore.md); `samples/ModularHost` moved to `IWorkerModule` and the module catalog.

### Changed

- Duplicate health check names now fail at startup through `ValidateOnStart`.
- `ConfigurationRedactor` refreshes its secrets when configuration reloads.
- CLI commands in the ASP.NET Core host send console logs to standard error, and `--json` suppresses console log output, so standard output contains only the JSON document.
- `LogFile:Scope=Run` is respected by CLI commands, which no longer write `logs/worker-*.json` in that mode.
- Environment prefixes (`WorkerAppIdentity.NormalizeEnvPrefix` and `WorkerKitEnvPrefix` in `WorkerKit.Hosting.targets`) accept single internal underscores between letters or digits, for example `MYAPP_IDP`. Leading, trailing, and consecutive underscores are rejected.
- README and `llms.txt` list all 12 NuGet packages; the connector template `cli.md` mentions `ASPNETCORE_ENVIRONMENT`.
- The CI and release workflows pack `WorkerKit.Hosting.AspNetCore`.

## [0.2.0-preview] - 2026-12-23

### Added

- **New NuGet packages:** `WorkerKit.Mcp`, `WorkerKit.Logging.Serilog`, `WorkerKit.Sql`, `WorkerKit.Sql.PostgreSql`, `WorkerKit.Sql.Sqlite` and `WorkerKit.Sql.SqlServer` (11 packages in total).
- **Modular host composition:** `WorkerAppBuilder.UseHostBuilder` lets an existing host builder (for example one used by JasperFx/Wolverine) be composed with WorkerKit, demonstrated by `samples/ModularHost` with coexistence docs.
- **Console log suppression:** `IConsoleLogControl.Suppress()`, `IWorkerCommand.SuppressConsoleLogging` and `RemoveWorkerConsoleLogging` keep interactive commands' console output clean, integrated with both Microsoft.Extensions.Logging and Serilog.
- **Built-in rolling JSON file logging:** host logging moved to Microsoft.Extensions.Logging with a built-in `FileLoggerProvider` enabled by `LogFile:Enabled`.
- **`WorkerKit.Logging.Serilog`:** optional Serilog integration, including `AddWorkerSerilog` configuration callback overloads and `samples/SerilogLogging`.
- **`WorkerKit.Mcp`:** stdio MCP server exposing agent-visible commands as tools, plus four opt-in resources: `workerkit://health`, `workerkit://config`, `workerkit://commands` and `workerkit://logs/tail` (`Mcp:LogTailLines`).
- Agent metadata and a public command catalog; CLI JSON output contract with logs written to stderr outside `run`.
- Portless health checks and `OTEL_SERVICE_NAME` support; telemetry hooks, shared host setup and streaming client options.
- **`WorkerKit.Sql`:** AOT-compatible core with SQL Server and PostgreSQL dialects, leases, inserts, migrations and bulk copy, plus the built-in persistent work queue (`WorkerKit.Sql.Queues` namespace) and thin provider packages `WorkerKit.Sql.PostgreSql`, `WorkerKit.Sql.Sqlite` and `WorkerKit.Sql.SqlServer`.
- **Cron scheduling:** `ScheduledWorker` in `WorkerKit.Hosting` using `Cronos` (5- and 6-field expressions).
- **Samples and docs:** `samples/SpectreDashboard` + `doc/spectre.md`, `samples/AspireAppHost` + `doc/aspire.md`, MQTT TLS/mTLS in `samples/Outbound` with AWS IoT Core and Azure IoT Hub guides, logging documentation.

### Changed

- AOT compatibility for `WorkerKit.Hosting` and `WorkerKit.Mcp`.
- `ExampleHost` moved from `src/ExampleHost` to `samples/ExampleHost`; samples are flat under the `samples` solution folder.
- VIES sample, ExampleHost and the connector template aligned with the queue writer APIs.
- `WorkerKit.Templates` (`AGENTS.md`) synced with this release; README, `llms.txt` and agent rules updated.

### Fixed

- PostgreSQL COPY types, SQLSTATE text and bare `SqlType` lengths.
- Windows test failures and .NET 8 SQL queue FIFO ordering.
- `NU1903` audit warning in `samples/AspireAppHost` by pinning `YamlDotNet` to `18.1.2`.
- Race condition in `ScheduledWorkerTests` that made CI flaky.

## [0.1.0-preview.2] - 2026-10-20

See the [GitHub release](https://github.com/pkolasin/WorkerKit/releases/tag/v0.1.0-preview.2).

[0.3.0-preview]: https://github.com/pkolasin/WorkerKit/compare/v0.2.0-preview...v0.3.0-preview
[0.2.0-preview]: https://github.com/pkolasin/WorkerKit/compare/v0.1.0-preview.2...v0.2.0-preview
[0.1.0-preview.2]: https://github.com/pkolasin/WorkerKit/releases/tag/v0.1.0-preview.2
