# Changelog

All notable changes to WorkerKit are documented in this file.
The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/). Versions follow [SemVer](https://semver.org/); preview releases may contain breaking changes.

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

[0.2.0-preview]: https://github.com/pkolasin/WorkerKit/compare/v0.1.0-preview.2...v0.2.0-preview
[0.1.0-preview.2]: https://github.com/pkolasin/WorkerKit/releases/tag/v0.1.0-preview.2
