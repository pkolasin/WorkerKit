# ASP.NET Core Hosting

`WorkerKit.Hosting.AspNetCore` runs a WorkerKit host inside ASP.NET Core. The same executable serves HTTP through Kestrel and answers the WorkerKit CLI (`run`, `check-config`, `health`, `modules`, `version`, `help`, and application commands). CLI commands run against the built `WebApplication` without starting Kestrel or acquiring the instance lock. The package targets `net8.0` and `net10.0`, references `WorkerKit.Hosting`, and uses the `Microsoft.AspNetCore.App` framework reference.

The reference sample is [samples/AspNetCoreHost](../samples/AspNetCoreHost).

## Install and wire the web host

```powershell
dotnet add package WorkerKit.Hosting.AspNetCore
```

There are two supported entry points. Both end with `app.RunWorkerKitAsync()`.

### `WorkerWebHost.CreateBuilder(args)`

```csharp
var builder = WorkerWebHost.CreateBuilder(args);
builder.AddWorkerKitWebHost(args, static options =>
{
    options.Identity = WorkerAppIdentity.Create(
        typeof(Program).Assembly,
        name: "MyWebHost",
        serviceName: "MyWebHost",
        envPrefix: "MYWEBHOST");
});

var app = builder.Build();
app.MapWorkerKitHealth();

return await app.RunWorkerKitAsync();
```

`WorkerWebHost.CreateBuilder` calls `WebApplication.CreateBuilder` with `ContentRootPath` set to `AppContext.BaseDirectory` unless a content root is specified explicitly: by `WebApplicationOptions.ContentRootPath`, by a `--contentRoot` argument (case-insensitive, `--` or `/` prefix), or by a non-empty `ASPNETCORE_CONTENTROOT` or `DOTNET_CONTENTROOT` environment variable. In those cases ASP.NET Core resolves the content root itself, so `WebApplicationFactory<TEntryPoint>` and `UseContentRoot` load files from the directory they choose. Static assets, `appsettings*.json`, and instance files then resolve the same way under a Windows Service, systemd, and Docker, independent of the process working directory. `ASPNETCORE_ENVIRONMENT` is preserved. The `WebApplicationOptions` overload applies the same rule. Because the content root is the output directory, copy `appsettings*.json` next to the assembly (`CopyToOutputDirectory`) when the project does not use the web SDK.

### `builder.AddWorkerKitWebHost(args)` on an existing builder

Use this when the application already creates its builder, for example with `WebApplication.CreateBuilder(args)` or an Aspire `DistributedApplication` service defaults setup:

```csharp
var builder = WebApplication.CreateBuilder(args);
builder.AddWorkerKitWebHost(args);
```

`AddWorkerKitWebHost` applies the normal WorkerKit host setup (identity, instances, layered configuration, console and file logging, health publishers, telemetry) through `AddWorkerKit`. It always sets `HttpHealthListener = false`, even when the callback sets it to `true`, because Kestrel serves health through `MapWorkerKitHealth` and the built-in `HttpListener` would compete for a port.

Other helpers on `WebApplicationBuilder`:

- `builder.GetWorkerCommands()` returns the `WorkerCommands` tree, for registering application commands and groups. It throws when `AddWorkerKitWebHost` has not been called.
- `builder.ConfigureWorkerCommands(configure)` runs the callback on the command tree. It can be called before `AddWorkerKitWebHost`; the callback is then deferred until WorkerKit is added.

## CLI before Kestrel

`await app.RunWorkerKitAsync()` parses the arguments and dispatches the selected command:

The application builds the `WebApplication` with `builder.Build()` before it calls `RunWorkerKitAsync()`. Every command that goes through `RunWorkerKitAsync()` therefore runs after `builder.Build()`, including `version` and `help`. If application code in `Program.cs` fails before that point, for example while loading certificates, those commands fail too. `WorkerWebHost.TryRunEarlyCommandAsync` avoids this for `version` and `health`; see below.

| Invocation | Behavior in `RunWorkerKitAsync()` |
|---|---|
| `run`, or no command | Validates startup options, acquires `InstanceLock` (unless `Instance:RequireLock` is `false`), starts Kestrel, and runs the web host until shutdown. On `Microsoft.AspNetCore.TestHost.TestServer` (`WebApplicationFactory<TEntryPoint>`), the instance lock is not acquired. |
| `check-config`, `health`, `modules`, application commands, `mcp serve` | Runs the command against the built host. Kestrel does not start and `InstanceLock` is not acquired. |
| `version`, `help` | Runs the command against the built host without starting Kestrel or acquiring `InstanceLock`. Unlike `WorkerApp`, the host has already been built by `builder.Build()`. |

### Early `version` and `health` before `builder.Build()`

```csharp
if (await WorkerWebHost.TryRunEarlyCommandAsync(args, identity) is { } earlyExit)
{
    return earlyExit;
}

var builder = WorkerWebHost.CreateBuilder(args);
builder.AddWorkerKitWebHost(args, options => options.Identity = identity);
// ...
```

`TryRunEarlyCommandAsync(args, identity, cancellationToken)` returns the exit code when the arguments select `version`, `--version`, or `health`, and `null` otherwise. It never creates a `WebApplicationBuilder`, builds a host, starts Kestrel, acquires the instance lock, or creates instance directories. `health` resolves the instance directory from `--instance-dir`, `--instance`, and the identity environment variables, reads `health.json`, and returns the usual `health` exit codes. This suits a container `HEALTHCHECK CMD dotnet <app>.dll health` even when certificates or a database are not configured. Pass the same identity that `AddWorkerKitWebHost` uses, so instance environment variables resolve the same way.

`help`, `--help`, `modules`, `check-config`, and application commands return `null`, because listing or running them needs the application command tree. They keep running through `app.RunWorkerKitAsync()` after `builder.Build()`.

### Guarded startup with `WorkerWebHost.RunAsync`

An ASP.NET Core host builds its `WebApplication` in `Main`, before WorkerKit dispatches the command. When module registration or `builder.Build()` throws there, for example because a module requires a connection string that is missing, the process ends with an unhandled exception and exit code 134. This happens even for `--help` or for a command that does not use that module. `WorkerWebHost.RunAsync` owns this startup sequence:

```csharp
public static async Task<int> Main(string[] args)
{
    return await WorkerWebHost.RunAsync(args, args =>
    {
        var builder = WorkerWebHost.CreateBuilder(args);
        builder.AddWorkerKitWebHost(args, options => options.Identity = identity);
        builder.AddBillingModule();
        var app = builder.Build();
        app.MapWorkerKitHealth();
        return app;
    }, identity);
}
```

`RunAsync(args, build, identity, cancellationToken)` runs `version` and `health` early, the same way as `TryRunEarlyCommandAsync`, so those commands do not call `build`. It then calls `build` with the original arguments and passes the returned application to `RunWorkerKitAsync`. When `build` throws, it writes `Host configuration failed: <message>` to standard error and returns `1`. With `--json`, it writes `{"ok":false,"error":{"code":"command_failed","message":"Host configuration failed: <message>"}}` to standard output instead. `HostAbortedException` from `build` is rethrown unchanged, so `WebApplicationFactory<TEntryPoint>` keeps working. Exceptions from `RunWorkerKitAsync` are not changed.

A `WorkerApp` host does not need this: its `ConfigureHost` callbacks run inside the command, and a registration failure is already reported with exit code `1`.

### Missing configuration in module registration

Guarding startup makes a registration failure readable, but `--help` and unrelated commands still fail, because the command tree is built together with the application. Modules should not throw during service registration because configuration is missing:

- Register the setting as options with a validator, and add `ValidateOnStart()` so `run` and `check-config` still fail fast.
- Read the setting when the service is created or used, for example in the factory of a database context, and throw the same message there only when the service is needed.
- A command that needs the setting resolves it through `IOptions<T>.Value` or the service, and reports the failure itself.

Then `--help`, `modules`, and commands of other modules keep working, and a command that needs the missing setting reports it with exit code `1`.

### Console logs and `LogFile:Scope` for CLI commands

`AddWorkerKitWebHost` classifies the arguments before the host is built. For every command other than `run`, console logs go to standard error, the same as `WorkerApp`. When `--json` is present, console log output is suppressed, so standard output contains only the JSON document. File logging and OTLP log export are not affected. With `LogFile:Scope=Run`, CLI commands do not write `logs/worker-*.json` or create `logs/worker-.lock`.

### `WebApplicationFactory<TEntryPoint>`

Integration tests that use `WebApplicationFactory<TEntryPoint>` work with an entry point that ends with `app.RunWorkerKitAsync()`. The factory passes `--environment`, `--contentRoot`, and `--applicationName` to the entry point; the CLI parser accepts these ASP.NET Core host settings case-insensitively, including the uppercase `--ENVIRONMENT=<value>` that the factory passes when `ASPNETCORE_ENVIRONMENT` is set. On the root command and `run`, configuration overrides such as `--Section:Key=value` are accepted, and on `TestServer` any other `--Key=value` setting from `UseSetting(...)` is accepted as well; the original arguments still reach `IConfiguration`. Other commands still reject unknown options. When host startup fails on `TestServer`, including a startup validation failure from `ValidateOnStart()`, the original exception propagates out of `RunWorkerKitAsync()` to the factory instead of being turned into exit code 1. The `HostAbortedException` that the factory uses to capture the started host propagates out of `RunWorkerKitAsync()`, and the application is not disposed in that case. Hosts on `TestServer` do not take the instance lock, so parallel test factories in one process do not fail on it.

For CLI commands other than `run`, `version`, and `help`, `RunWorkerKitAsync` attaches the endpoints mapped on the `WebApplication` to the DI `EndpointDataSource`. A command can inject `EndpointDataSource` and inspect the mapped routes, for example to export an OpenAPI document or list routes, without binding a port. `samples/AspNetCoreHost` shows this with `catalog routes`.

`RunWorkerKitAsync` disposes the `WebApplication` before it returns and returns the command exit code. Return it from `Main`. The only exception is `HostAbortedException` from `WebApplicationFactory<TEntryPoint>`, which propagates without disposing the application.

Exit codes follow the WorkerKit CLI: `0` on success and `1` on error, including invalid configuration or arguments. The `health` command, which reads `health.json`, uses `0` for Healthy or Degraded, `1` for Unhealthy, `2` when the file is missing, `3` when it is stale, and `4` when it cannot be read.

## Kestrel health endpoints

`app.MapWorkerKitHealth()` maps health endpoints on Kestrel:

| Endpoint | Checks | Healthy | Degraded | Unhealthy |
|---|---|---|---|---|
| `/health` | All checks | 200 | 200 | 503 |
| `/health/live` | Tag `live` | 200 | 200 | 503 |
| `/health/ready` | Tag `ready` | 200 | 503 | 503 |
| `/health/startup` | Tag `startup`, opt-in | 200 | 503 | 503 |

WorkerKit's built-in checks already carry these tags: `self` (`live`), `workers` (`live`, `ready`), `instance-dirs` (`ready`), and `data-store` (`ready`). Tag application checks the same way.

The options are `WorkerWebHealthOptions`, bound from the `Health` configuration section by `AddWorkerKitWebHost`. The optional callback of `MapWorkerKitHealth(configure)` is applied on top of the bound options.

| Option | Default | Meaning |
|---|---|---|
| `BasePath` | `/health` | Prefix for all health endpoints. |
| `MapLiveness` | `true` | Map `{BasePath}/live`. |
| `MapReadiness` | `true` | Map `{BasePath}/ready`. |
| `MapStartup` | `false` | Map `{BasePath}/startup`. |
| `DetailMode` | `SummaryOnly` | `SummaryOnly` or `Detailed`. |
| `AllowDetailed` | `null` | Per-request `Func<HttpContext, bool>` that allows details while `DetailMode` is `SummaryOnly`. |
| `RequireHosts` | `null` | Host patterns passed to `RequireHost`, for example to limit probes to a management host or port. |

### Detail mode

- `SummaryOnly` (default) returns `{ "status", "instance", "version" }` and the status code. Load balancers, Docker, and Kubernetes need nothing more, and check names, descriptions, and data do not leave the public port.
- `Detailed` adds `entries`: each check's status, description, `duration`, and `data`. Descriptions and data values pass through `IRedactor`, so configured secrets are masked.

The library does not switch to `Detailed` automatically in Development. The response shape does not depend on `ASPNETCORE_ENVIRONMENT`, so tests and deployments without a configured environment behave the same. Turn details on explicitly:

```json
{
  "Health": {
    "DetailMode": "Detailed"
  }
}
```

`samples/AspNetCoreHost/appsettings.Development.json` does this for local development. `AllowDetailed` can allow details per request, for example only for an authenticated administrator or only on an internal management port, while the public port stays `SummaryOnly`. Because the options come from `IOptions<WorkerWebHealthOptions>`, a configuration source added late, such as database configuration, can still set `Health:DetailMode`.

Responses set `Content-Type: application/json; charset=utf-8` and `Cache-Control: no-store`. Every mapped health endpoint calls `AllowAnonymous()`, so applications with `UseAuthorization()` or a fallback authorization policy do not return `401` to probes. Use `RequireHosts` to restrict who can reach them.

### `health.json` and the `health` command

The Kestrel endpoints do not replace `health.json`. While `run` is active, the health publishers still write `health.json` in the instance directory, and the `health` CLI command reads that file with the exit codes listed above. Operators and container `HEALTHCHECK` instructions can use either the HTTP endpoints or `health`. The `health` command output includes `entries`, so it is a local way to see per-check details even when the HTTP endpoints use `SummaryOnly`.

## Modules

WorkerKit keeps a module registry (variant B): modules are described, listed, and registered idempotently, but each module still registers its services and commands explicitly.

- `WorkerModuleDescriptor(Name, Description, Version, CommandGroups, HealthCheckPrefixes)` describes one module. Names are compared ignoring case.
- `IWorkerModuleCatalog` exposes `Modules` and `Contains(name)`. It is registered in DI, and the same catalog instance is shared by the application builder and every host that its commands build.
- The built-in `modules` command lists the catalog. `modules --json` writes `{"ok":true,"data":{"modules":[...]}}`. Logs go to standard error.

Two registration styles write into the same catalog:

| Style | API | Where |
|---|---|---|
| Descriptor or extension method | `builder.RegisterWorkerModule(descriptor)`, `builder.RegisterWorkerModule(name, description)`, `builder.TryRegisterWorkerModule(descriptor)`; on `WorkerAppBuilder`: `app.RegisterModule(...)` | `WorkerKit.Hosting`, on any `IHostApplicationBuilder` |
| Class-based | `IWorkerModule` with `app.AddModule<T>()` / `app.AddModule(module)` | `WorkerKit.Hosting`, on `WorkerAppBuilder` |
| Class-based web module | `IWebWorkerModule` with `builder.AddWebModule<T>()` / `builder.AddWebModule(module)`, mapped by `app.MapWebModules()` | `WorkerKit.Hosting.AspNetCore` |

`IWorkerModule` has `Name`, optional `Description`, and `Configure(WorkerAppBuilder app)`. `IWebWorkerModule` has `Name`, optional `Description`, `Configure(WebApplicationBuilder builder, WorkerCommands commands)`, and `MapEndpoints(IEndpointRouteBuilder endpoints)`. Both interfaces also have optional `Version`, `CommandGroups`, and `HealthCheckPrefixes` (default `null`); `AddModule` and `AddWebModule` copy them into the `WorkerModuleDescriptor`, so `modules --json` lists them for class-based modules. `MapWebModules()` calls `MapEndpoints` for every web module that was added.

All `AddModule` and `AddWebModule` calls are idempotent by module name: when a module with the same name is already registered, the second call is skipped and `Configure` is not called again. `RegisterWorkerModule` can be called before or after WorkerKit is added to the builder; modules registered earlier are kept.

`samples/ModularHost` uses `IWorkerModule` with `AddModule<T>()`. `samples/AspNetCoreHost` combines an extension-method module (`AddCatalogModule`, which calls `RegisterWorkerModule`) with a class-based web module (`DiagnosticsWebModule`).

### Splitting a module core from its optional HTTP surface

A module that one host uses in-process and another host exposes over HTTP can be split with extension methods. No extra module interface is needed.

- The core registers services, in-process contracts, workers, and CLI commands. Write it on `IHostApplicationBuilder`, so the core project does not need an ASP.NET Core reference. It records itself with `TryRegisterWorkerModule`, which is idempotent by module name, the same rule as `AddModule<T>()`.
- `builder.IsWorkerModuleRegistered(name)` reports whether a module is registered, ignoring case. It uses the same catalog as `TryRegisterWorkerModule`.
- `builder.ConfigureWorkerCommands(commands => ...)` on `IHostApplicationBuilder` adds CLI commands from a core that does not reference ASP.NET Core. When a command catalog is already attached, the callback runs immediately. Otherwise it is queued and runs, in registration order, when `AddWorkerKitWebHost` or `WorkerCommands.AttachHostBuilder` attaches the catalog. The `WebApplicationBuilder` overload shares the same queue, so callbacks from both overloads keep their relative order.
- A host built by a `WorkerAppBuilder` command (`ConfigureHost` or `UseHostBuilder`) is created after the command was selected, so commands can no longer be added. A `ConfigureWorkerCommands` callback on such a builder is not applied, and a warning is written to standard error through a temporary console logger. The warning does not reach the host's logging, such as the file log or Serilog. Register those commands before the host is built, through `app.Commands`. A plain `AddWorkerKit` host that never attaches a command catalog leaves queued callbacks unused.
- The optional HTTP part registers its own services in `AddBillingHttpEndpoints`, maps endpoints in `MapBillingEndpoints`, and adds middleware in `UseBillingMiddleware`. Make it idempotent with a marker service owned by the application. It does not write to the module catalog again.
- Check for a missing core with the marker service that the core registers, and throw `InvalidOperationException` when it is absent. After the host is built, `IWorkerModuleCatalog.Contains(name)` answers the same question.
- The host decides middleware order. A module limits its middleware to its own paths with `UseWhen`.

```csharp
public static TBuilder AddBillingModule<TBuilder>(this TBuilder builder)
    where TBuilder : IHostApplicationBuilder
{
    if (!builder.TryRegisterWorkerModule(new WorkerModuleDescriptor("billing", "Billing.")))
    {
        return builder;
    }

    builder.Services.AddSingleton<BillingCoreMarker>();
    builder.Services.AddSingleton<BillingService>();
    builder.ConfigureWorkerCommands(commands =>
        commands.AddGroup("billing", group => group.Add<BillingStatusCommand>()));
    return builder;
}

public static WebApplicationBuilder AddBillingHttpEndpoints(this WebApplicationBuilder builder)
{
    if (builder.Services.All(descriptor => descriptor.ServiceType != typeof(BillingCoreMarker)))
    {
        throw new InvalidOperationException("AddBillingModule must be called before AddBillingHttpEndpoints.");
    }

    if (builder.Services.Any(descriptor => descriptor.ServiceType == typeof(BillingHttpMarker)))
    {
        return builder;
    }

    builder.Services.AddSingleton<BillingHttpMarker>();
    // Register authentication schemes and other HTTP-only services here.
    return builder;
}

public static WebApplication UseBillingMiddleware(this WebApplication app)
{
    app.UseWhen(
        context => context.Request.Path.StartsWithSegments("/billing"),
        branch => branch.UseMiddleware<BillingMiddleware>());
    return app;
}
```

### Additive `AddGroup`

`AddGroup` merges when a group with the same name already exists instead of failing. The first non-empty description wins. Separate modules, or one module split across calls, can therefore contribute commands to the same group. `samples/ModularHost` reopens the `audit` group to add `audit purge`. A name that is already used by a command or alias in the same group is still an error.

### Duplicate health check names

Two modules can accidentally register health checks with the same name. WorkerKit validates `HealthCheckServiceOptions` on start and fails fast when check names collide (comparison ignores case). The failure happens during `run` and during `check-config`, before the host starts serving. Give each module its own check name prefix, and record it in `WorkerModuleDescriptor.HealthCheckPrefixes`.

## Configuration layering and late configuration sources

An ASP.NET Core host keeps the WorkerKit configuration order. Later sources win:

1. `appsettings.json`
2. `appsettings.{Environment}.json`
3. Instance `appsettings.json` and `appsettings.{Environment}.json` for a named instance
4. User secrets in Development
5. Environment variables
6. Command line

WorkerKit inserts its instance files right after the other `appsettings*.json` files and inserts user secrets just before environment variables. It never clears or replaces `builder.Configuration.Sources`. An application can therefore append its own `IConfigurationSource`, for example configuration stored in an encrypted database:

```csharp
var builder = WorkerWebHost.CreateBuilder(args);
((IConfigurationBuilder)builder.Configuration).Add(new DatabaseConfigurationSource(connectionString));
builder.AddWorkerKitWebHost(args);
```

- A source added at the end overrides files, user secrets, environment variables, and the command line.
- Add the source before `AddWorkerKitWebHost` when the database should also override bootstrap values that WorkerKit reads while it sets up the host, such as the instance environment, `LogFile:*`, and `Telemetry:*` / `OTEL_*`. Everything resolved later, including `IOptions<T>`, `IOptionsMonitor<T>`, `IConfiguration` from DI, and `WorkerWebHealthOptions`, sees the source wherever it was added, as long as it is added before `builder.Build()`.
- CLI commands build the same host, so they load the database source too. `check-config` therefore verifies access to the database configuration. Make sure the source tolerates `version` and `--help` in an environment without the database, or add it only when its bootstrap connection string is present.

### Redaction and live reload

`ConfigurationRedactor` is the `IRedactor` built from configuration. It is created from DI after `builder.Build()`, so secrets loaded from a late source are captured and redacted in logs, `health.json`, and detailed health responses. It subscribes to `configuration.GetReloadToken()`, so secrets that appear or change after a reload, for example after rotation in the database, are redacted from then on. Values captured earlier stay known, so older log lines that contain a previous secret are still masked. The redactor is disposed with the host.

## OpenTelemetry for ASP.NET Core

`AddWorkerKitWebHost` enables telemetry by default (`WorkerHostOptions.EnableTelemetry = true`, unlike `WorkerApp` and `AddWorkerKit`, where the default is `false`) and adds ASP.NET Core instrumentation to traces and metrics. Opt out with `options.EnableTelemetry = false`.

- Trace instrumentation filters out requests to the health base path and its sub-paths (`/health`, `/health/live`, `/health/ready`, `/health/startup`, and any custom `BasePath` passed to `MapWorkerKitHealth`), so probe traffic does not flood traces.
- The instrumentation keeps its default behavior for request headers, so sensitive headers such as `Authorization` and `Cookie` are not recorded.
- Export still follows the WorkerKit rule: export stays off unless `OTEL_EXPORTER_OTLP_ENDPOINT` is set.

Modules add their own sources with `builder.AddActivitySource(name)` and `builder.AddMeter(name)`. Use `builder.ConfigureWorkerTracing(tracing => ...)` and `ConfigureWorkerMetrics` to add more instrumentation or processors.

```csharp
builder.AddCatalogModule(); // calls builder.AddActivitySource(...) and builder.AddMeter(...)
builder.ConfigureWorkerTracing(static tracing => tracing.AddSource("MyApp.Custom"));
```
