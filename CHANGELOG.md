# Changelog

All notable changes to WorkerKit are documented in this file.
The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/). Versions follow [SemVer](https://semver.org/); preview releases may contain breaking changes.

## [Unreleased]

### Breaking and behavior changes

- **Custom commands no longer run full startup validation by default.** `IWorkerCommand.ValidateOptions` now defaults to `false`. A custom command, including `mcp serve`, no longer runs every `IStartupValidator` before it executes, so settings that the command never reads, such as options of another module in a multi-module host, do not stop it. Options registered with `ValidateOnStart` are still validated when the command reads them through `IOptions<T>.Value`, `IOptionsSnapshot<T>`, or `IOptionsMonitor<T>`, and the failure is reported as `Configuration is invalid` with exit code 1. `run` and `check-config` still run every startup validator, and the built-in diagnostics are unchanged. Migration: a command that must not start unless the whole host configuration is valid sets `public static bool ValidateOptions => true;`. A command that already sets `ValidateOptions => false` needs no change. A command that writes data based on configuration it reads directly from `IConfiguration`, without options validation, should resolve its options or opt in before it writes.

- **HTTP total timeout covers the response body.** `AddWorkerHttpClient`, `AddRestClient`, and `AddResilientJsonClient` now enforce `Resilience:TotalRequestTimeoutSeconds` until the response body has been read, including reads after `ResponseHeadersRead`, with resilience enabled or disabled. A legitimate response that is still being read when the total limit expires now times out. Previously the configured timeouts stopped when the response headers arrived, and a stalled or slow body could continue past the limit. Long transfers belong to `AddStreamingClient`, which is unchanged. A body timeout uses the same exception type as a timeout before the headers for that registration, is distinguishable from caller cancellation, and does not retry the request.

### Changed

- **SQL Native AOT documentation is consistent.** The README no longer lists WorkerKit.Sql as outside the AOT tier. WorkerKit.Sql, WorkerKit.Sql.PostgreSql, and WorkerKit.Sql.Sqlite are AOT-compatible: queue payloads need a source-generated `JsonTypeInfo<T>`, and a Native AOT publish that uses bulk copy currently reports IL2078 at `BulkColumn<T>.ClrType`. WorkerKit.Sql.SqlServer remains outside the AOT tier. See [doc/aot.md](doc/aot.md#sql).

- **HTTP client guidance and connector template favor Native AOT.** The README and HTTP client documentation lead with `AddRestClient` and a source-generated `JsonSerializerContext`, and compare the HTTP client registrations. The `workerkit-connector` template now generates `AddRestClient` with a source-generated `JsonSerializerContext` instead of the reflection-based `AddResilientJsonClient`; its sample client reads a JSON item through `WorkerRestClient`.

- **Bulk column types preserve public fields and properties.** `BulkColumn<T>.ClrType`, its constructor parameter, and `BulkColumn<T>.For<TValue>` declare the trimming requirements of the SQL Server bulk stage writer, removing IL2072.

- **A total-only HTTP timeout is allowed when retries are disabled.** When `Resilience:MaxRetryAttempts` is 0, `TotalRequestTimeoutSeconds` may be less than or equal to `AttemptTimeoutSeconds`. If the attempt timeout is longer than the total timeout, the effective attempt timeout is clamped to the total timeout. When retries are enabled, the total timeout must still be greater than the attempt timeout. The circuit-breaker sampling rule is unchanged. Configurations that were valid before remain valid.

- **Connector template binds options without reflection.** The `workerkit-connector` template binds `SampleWorkerOptions` with `AddBoundOptions` and the generated `SampleWorkerOptionsValidator`, and enables `EnableConfigurationBindingGenerator`. A Native AOT publish of the generated connector reports no IL warnings.

### Added

- **`AddBoundOptions<TOptions>` for Native AOT.** `AddBoundOptions<TOptions>(section, bind)` binds options with an application delegate, validates on start, reloads when configuration changes, and records the section so `check-config` lists its keys. It does not bind with reflection or validate data annotations. Pair it with the configuration binding generator and an `IValidateOptions<TOptions>`, preferably a source-generated `[OptionsValidator]`. See [doc/aot.md](doc/aot.md).
- **AOT-safe `AddStreamingClient` overloads.** `AddStreamingClient(name, section)` registers a named streaming `HttpClient`, and `AddStreamingClient<TClient, TImplementation>(section)` registers a typed client that injects `HttpClient`. Both bind `HttpClientEndpointOptions` without reflection, keep `BaseAddress` optional, and have an overload with `configureDefaults` and `configure` callbacks.
- **Native AOT guide and migration guide.** [doc/aot.md](doc/aot.md) lists the reflection-based public APIs and their replacements. [doc/http-client.md](doc/http-client.md#migrating-from-the-reflection-based-http-clients) describes the migration from `AddResilientJsonClient` and the generic `AddStreamingClient`.

- **`WorkerWebHost.RunAsync` for ASP.NET Core hosts.** `WorkerWebHost.RunAsync(args, build, identity, cancellationToken)` runs `version` and `health` early, builds the application with the `build` callback, and dispatches the selected command through `RunWorkerKitAsync`. When `build` throws, for example during module registration or `builder.Build()`, it writes `Host configuration failed: <message>` to standard error and returns 1, instead of ending the process with an unhandled exception. With `--json`, it writes the JSON error document with code `command_failed`. `HostAbortedException` is rethrown unchanged. See [doc/aspnetcore.md](doc/aspnetcore.md).

- **Experimental macOS launchd deployment.** `dotnet publish` writes `deploy/launchd/` with install, update, and uninstall scripts and plist templates. A LaunchDaemon runs as a non-privileged `UserName`. `--agent` installs a LaunchAgent for the current user. The plist passes `--instance-dir`, sets `ExitTimeOut` to 45 seconds, and restarts only after a non-zero exit. Update and uninstall keep configuration and data unless `--purge` is set. The scripts do not sign binaries or remove quarantine. The macOS installer records `DOTNET_ROOT` from the installing shell when it is set. See [doc/deploy.md](doc/deploy.md).

### Deprecated

- **`AddResilientJsonClient` and the generic `AddStreamingClient` are obsolete.** Both bind options with reflection and are not compatible with Native AOT or trimming. They keep working and report CS0618, and they are planned for removal before 1.0. Replace `AddResilientJsonClient` with `AddRestClient` and a source-generated `JsonSerializerContext`, or with `AddWorkerHttpClient(name, section).AddTypedClient<T>()`, and register extra options with `AddBoundOptions`. Replace the generic `AddStreamingClient` with the named or typed overload. Migration changes the injected client type unless `AddTypedClient` is used, and changes timeout and circuit-breaker exceptions from Polly exceptions to `TaskCanceledException` or `HttpRequestException`.

### Fixed

- **Bulk column CLR type has no IL2078 trimming warning.** `BulkColumn<T>.ClrType` reads from an explicit backing field with the same `DynamicallyAccessedMembers` annotation, because the compiler does not copy the annotation of an auto-property to its backing field. A Native AOT publish with SQLite or PostgreSQL bulk copy no longer reports IL2078. The public API is unchanged.

- **Deterministic queue idle test.** The test for a failing OnIdleAsync callback now runs each iteration with a controlled clock and observes the degraded state before the next successful iteration clears it.

## [0.4.0-preview] - 2026-12-30

### Breaking and behavior changes

- **Queue attempts now count processing attempts.** In 0.3.0-preview, every claim permanently increased `WorkItem<T>.Attempt`. `SqlWorkQueue<T>` and `InMemoryWorkQueue<T>` now give the attempt back (subtract 1, never below 0) when an item is returned unprocessed: on graceful shutdown, including a handler that shutdown canceled midway; for claimed items that were never started; and for `ReleaseRemainingAsync()`. A handler failure, reaching `MaxRenewalDuration`, an expired lease, and a process crash still consume the attempt. `ReleaseAsync()` and `ReleaseBatchAsync()` still release an item for another attempt and keep the attempt counted. To return an unprocessed item yourself, call `ReturnUnprocessedAsync()` or `ReturnUnprocessedBatchAsync()`. Retry delay remains `RetryDelay * Attempt`, and requeueing from quarantine still resets `Attempt` to 0. If your own code used `Attempt` as the total number of claims, do not rely on that meaning anymore.
- **Lease fencing uses a unique lease id.** Every `ClaimAsync()` of `SqlWorkQueue<T>` writes `{workerId}#{guid}` into the existing `leased_by` column and returns it in the new init property `WorkItem<T>.LeaseId`; `InMemoryWorkQueue<T>` also assigns a unique lease id. Complete, release, unprocessed return, dead-letter, and renew, both single and batch, now check each item's `LeaseId` and `Attempt`. An item without `LeaseId` is treated as stale: settlement throws, and renewal returns null or omits the item. The positional constructor and `Deconstruct` are unchanged and do not carry `LeaseId`. To modify a claimed item, copy it with `with`, for example `item with { LeaseUntil = renewed }`, which keeps `LeaseId`.
- **Custom SQL on `leased_by`.** Queries that matched an exact worker id, such as `leased_by = 'worker-a'`, no longer match new leases. Match the prefix `{workerId}#` instead, and recover the worker id as the part before the last `#`. The column keeps its name and size; there is no new column, migration, or backfill, and `WorkLeaseSql` is unchanged.
- **Worker id length limit.** `SqlQueueOptions.WorkerId`, or the generated worker id, may be at most 367 characters so that the lease id fits `NVARCHAR(400)` on SQL Server. Constructing the queue with a longer id throws `ArgumentException`. Shorten a longer configured `WorkerId`.
- **Old and new versions side by side.** A 0.3.0-preview process and a 0.4.0-preview process cannot complete, release, dead-letter, or renew each other's leases, because they write different values to `leased_by`. Those items become available again when their leases expire, and delivery remains at-least-once. A 0.3.0-preview process also does not give the attempt back when it returns an item on shutdown. Upgrade all replicas that share a queue together, or allow outstanding leases to expire during the upgrade. No schema change is needed to roll back.
- **Over-limit items are quarantined without running the handler.** A failure at `Attempt >= MaxAttempts` still quarantines the item. In addition, `QueueWorker<T>` and `BatchQueueWorker<T>` now quarantine a claimed item whose `Attempt > MaxAttempts` without calling the handler, with a reason stating the attempt and the limit. This happens after repeated crashes or lease expirations, after lowering `MaxAttempts`, or for items that accumulated claims under 0.3.0-preview. Fix the cause and requeue the item from quarantine, which resets its attempt, or raise `MaxAttempts` before requeueing.
- **In-memory settlement after renewal.** `InMemoryWorkQueue<T>` previously required the item's `LeaseUntil` to match for complete, release, and fail. It now identifies the lease by `LeaseId` and `Attempt`, so an earlier copy of the same lease can settle it after a renewal. Renewal in this queue still also compares `LeaseUntil`. No action is required; keep passing the claimed item or a `with` copy.
- **Unified partial acknowledgment.** `IBatchMessageQueue<T>`, `BoundedMemoryQueue<T>`, `WorkQueueBatch<T>`, and `QueueBatchContext<T>` use the same cursor semantics: `AcknowledgeAsync(count)` completes the first `count` remaining items and keeps the rest pinned or leased, and the batch ends when all its items have been handled. These APIs were added during 0.4.0 development and were not part of 0.3.0-preview; this entry matters only if you used an unreleased build. Continue processing the remaining items of the same batch, and call `WorkQueueBatch<T>.ReleaseRemainingAsync()`, `QueueBatchContext<T>.ReleaseRemainingAsync()`, or `IBatchMessageQueue<T>.ReleaseBatchAsync()` to give unprocessed items back. Custom `IBatchMessageQueue<T>` implementations must keep the remainder pinned after a partial acknowledgment; `DeadLetterAsync()` after a partial acknowledgment no longer throws `NotSupportedException` for them.
- **SIGTERM and Ctrl+C shutdown.** In 0.3.0-preview, System.CommandLine terminated the process 2 seconds after SIGTERM or Ctrl+C, with exit code 143 or 130. On `run` and on a bare invocation, the host lifetime now handles the signal, so the full `HostOptions:ShutdownTimeout`, pipeline drain, and telemetry and log flush can finish, and a clean shutdown exits with 0. Other CLI commands cancel their token and have 30 seconds to clean up; they exit with their own return code, or with 143 (SIGTERM) or 130 (SIGINT) after the grace period. Set `HostOptions:ShutdownTimeout` to the time your workers need, and make sure the container or service manager waits at least that long before killing the process. Orchestration that expected 143 or 130 from a stopped `run` should also accept 0.
- **HTTP retries no longer repeat unsafe methods by default.** `Resilience:RetryUnsafeMethods` defaults to `false`, so POST, PUT, PATCH, DELETE, and CONNECT requests are not retried. This also changes `AddResilientJsonClient`, which in 0.3.0-preview retried those methods. Set `Resilience:RetryUnsafeMethods` to `true` to restore the previous behavior.
- **Workers share `WorkerBase`; rebuild required.** `Context`, `Logger`, `WorkerName`, `IsEnabled`, and `LogDisabled` moved from `PeriodicWorker` and `ScheduledWorker` to the new common base class `WorkerBase : BackgroundService`. `ExecuteAsync()` is now sealed on `WorkerBase`, and the worker loop is in `ExecuteWorkerAsync()`. The `WorkerModuleDescriptor` constructor has an additional optional `WorkerTypes` parameter; its previous `Deconstruct` remains. Source code keeps compiling unless a subclass overrode `ExecuteAsync()`: override `ExecuteWorkerAsync()` instead. Rebuild applications and libraries compiled against 0.3.0-preview.
- **New built-in `workers` command.** `workers` is reserved as a root CLI command. Rename any application command named `workers`, or put it in a command group.
- **Status, health check, and local control channel are enabled by default.** The host now registers the `worker-status` health check (live and ready), which reports Degraded or Unhealthy according to worker states and therefore affects the overall health result, publishes `workers.json`, and opens a local IPC channel for the current user so that `workers` can read status and control workers. Rename any custom health check called `worker-status`. Set `Ipc:Enabled` to `false` to turn off the control channel.

### Added

- **Continuous workers:** `ContinuousWorker` runs long-lived work with `WorkerRestartPolicy`, an activity watchdog (`ActivityWatchdogOptions`), and `PermanentWorkerException` for failures that must not be retried. See [doc/continuous-workers.md](doc/continuous-workers.md).
- **Worker status:** `IWorkerStatusRegistry`, `IWorkerStatusReader`, and asynchronous `IWorkerStateObserver` observers. Status is available through `workers.json`, the `/status` route of the health listener, `app.MapWorkerKitStatus()` in ASP.NET Core, the `workers [--json]` command, and the opt-in MCP resource `workerkit://workers` (`AddWorkers()`).
- **Configured worker instances:** `WorkerTypeRegistry` and `ConfiguredWorkerHost` create multiple instances of workers derived from `WorkerBase` from `Workers:Instances`, validated by `check-config`. `WorkerModuleDescriptor` reports the worker types of a module.
- **Common worker base and runtime control:** `WorkerBase` brings identity, status, pause, resume, restart, stop, and start to all worker types through `IWorkerController`. Use `workers restart|pause|resume|stop|start <name> [--json]` over local IPC (Named Pipes on Windows, a Unix domain socket on Linux and macOS). The MCP control tools `workers_restart`, `workers_pause`, `workers_resume`, `workers_stop`, and `workers_start` are hidden unless `Ipc:ExposeControlToAgents = true` and `Mcp:AllowedRisk = Destructive`, and require confirmation.
- **Periodic worker startup:** `PeriodicWorker.RunOnStartup` defaults to `true`, which keeps the previous behavior. Override it to return `false` to wait one interval before the first iteration in interval mode.
- **Pipeline:** `BoundedMemoryQueue<T>` (`IBatchMessageQueue<T>`) with backpressure modes and dead-lettering, `MessageRouter<T>` for fan-out, and `WorkQueueBatch<T>` for partial acknowledgment over any `IWorkQueue<T>`. See [doc/pipeline-and-control.md](doc/pipeline-and-control.md) and `samples/IngestGateway`.
- **Ordered pipeline shutdown:** `services.AddWorkerPipelineShutdown(configuration)` stops `Input` workers, drains registered queues, and then stops `Output` workers, configured through `Workers:Shutdown`.
- **Batch queue settlement and capacity:** `IWorkQueue<T>` has default methods `CompleteBatchAsync()`, `ReleaseBatchAsync()`, and `RenewLeaseBatchAsync()`; `SqlWorkQueue<T>` overrides the first two to run in one transaction and renews in chunks. `SqlQueueOptions.MaxPendingItems` caps active SQL queue items and throws `WorkQueueFullException` when exceeded; the default is unlimited.
- **Unprocessed returns:** `IWorkQueue<T>.ReturnUnprocessedAsync()` and `ReturnUnprocessedBatchAsync()`. Their default implementations call `ReleaseAsync()` and `ReleaseBatchAsync()`, so existing custom queues keep working; implement them in a custom queue to give attempts back.
- **Batch queue worker:** `BatchQueueWorker<T>` processes a whole batch through `ProcessBatchAsync(QueueBatchContext<T>, ...)` over `IWorkQueue<T>` or `IBatchMessageQueue<T>`. Register it with `AddBatchQueueWorker` or `AddInMemoryBatchQueueWorker`; no `IWorkItemHandler<T>` is needed.
- **Idle handling and wait timeouts:** `QueueWorkerOptions.IdleTimeout` and `IdleMode` (`Repeat` or `OncePerIdlePeriod`) trigger `OnIdleAsync()`; idle handling is off by default. `IBatchMessageQueue<T>.PeekBatchAsync()` and `WorkQueueBatch.ClaimAsync()` have overloads that wait up to a timeout.
- **Automatic lease renewal:** set `QueueWorkerOptions.AutoRenewLease` to `true` (default `false`) to renew leases every third of `LeaseDuration` in `QueueWorker<T>` and `BatchQueueWorker<T>`, up to `MaxRenewalDuration` (default 1 hour). A lost lease cancels the handler; reaching `MaxRenewalDuration` counts as a failure. Starting a worker with renewal on a queue without `SupportsLeaseRenewal` fails immediately. `WorkQueueBatch<T>.RenewLeaseAsync()` renews a batch manually.
- **AOT-compatible REST client:** `AddRestClient` and `WorkerRestClient` provide source-generated JSON requests, `RestResult<TValue, TError>`, and `RestClientException`, plus AOT-safe JSON Merge Patch, JSON Patch, and `If-Match` support. `HttpClientEndpointOptions.Auth` and `Tls` configure bearer, basic, and API key authentication, custom CAs, client certificates, and certificate pinning, also for `AddResilientJsonClient` and `AddStreamingClient`. See [doc/http-client.md](doc/http-client.md).
- **HTTP client pipeline and retry controls:** `AddWorkerHttpClient` registers only the configured pipeline and returns `IHttpClientBuilder`. It and `AddRestClient` accept `configureDefaults` (before binding) and `configure` (after binding) callbacks, and translate Polly timeouts into `TaskCanceledException` and open circuits or rate-limit rejections into `HttpRequestException`. `Resilience:MaxRetryAttempts` accepts 0, which disables retries. `Resilience:Enabled = false` turns off all resilience strategies, including the rate limiter, and uses `HttpClient.Timeout` set to `TotalRequestTimeoutSeconds`.
- **Module and command helpers:** `IsWorkerModuleRegistered()` and `ConfigureWorkerCommands()` on `IHostApplicationBuilder`.
- **Documentation for coding agents:** rewritten `llms.txt`, the generated complete reference `llms-full.txt`, `context7.json`, updated package READMEs, and installation instructions for the connector Agent Skill. The repository includes `integration.runsettings` for running SQL integration tests in Visual Studio.

### Changed

- SQL queue items that are available immediately now use the database clock for `available_at` after enqueue, release, and requeue. Positive delays still use the injected `TimeProvider`.
- The heartbeat health check no longer reports intentionally paused or stopped workers as stale.
- Every NuGet package includes the copyright notice and the `LICENSE` file.
- The issue template link for RFC and architectural discussion points to the Ideas category of GitHub Discussions.

### Fixed

- A failed startup on Windows now reports the original exception instead of an `ObjectDisposedException` from a disposed EventLog logger provider.
- `WebApplicationFactory<TEntryPoint>` again reports the original startup failure, because the TestServer host stays alive after that failure.
- Restarting, starting, or stopping a `ContinuousWorker` right after it became permanently `Faulted` no longer times out or leaves the worker in the wrong state.
- When automatic renewal loses several leases at once, `QueueWorker<T>` marks all of them as lost before canceling handlers, so no other item with a lost lease starts.
- A second consumer on `BoundedMemoryQueue<T>` gets an error that explains the alternatives for competing consumers and fan-out.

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

[0.4.0-preview]: https://github.com/pkolasin/WorkerKit/compare/v0.3.0-preview...v0.4.0-preview
[0.3.0-preview]: https://github.com/pkolasin/WorkerKit/compare/v0.2.0-preview...v0.3.0-preview
[0.2.0-preview]: https://github.com/pkolasin/WorkerKit/compare/v0.1.0-preview.2...v0.2.0-preview
[0.1.0-preview.2]: https://github.com/pkolasin/WorkerKit/releases/tag/v0.1.0-preview.2
