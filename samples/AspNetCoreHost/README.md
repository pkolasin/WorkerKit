# WorkerKit AspNetCoreHost Sample

A standalone reference ASP.NET Core host built on `WorkerKit.Hosting.AspNetCore`:

1. **Web host wiring** — `WorkerWebHost.CreateBuilder(args)` (content root `AppContext.BaseDirectory`, `ASPNETCORE_ENVIRONMENT` preserved), `builder.AddWorkerKitWebHost(args, ...)`, and `return await app.RunWorkerKitAsync();`.
2. **CLI before Kestrel** — `version`, `help`, `check-config`, `health`, `modules`, and application commands run against the built `WebApplication` without starting Kestrel or acquiring `InstanceLock`. Only `run` (or no command) starts Kestrel under the lock.
3. **Both module styles on one `IWorkerModuleCatalog`**:
   - Extension-method style: `AddCatalogModule()` calls `RegisterWorkerModule(...)`, registers validated `CatalogOptions`, `AddActivitySource` / `AddMeter`, the `catalog:store` health check (tag `ready`), and the `catalog` CLI group. `MapCatalogEndpoints()` maps `/catalog` and `/catalog/{id}`.
   - Class-based style: `DiagnosticsWebModule : IWebWorkerModule`, registered with `builder.AddWebModule<DiagnosticsWebModule>()` and mapped with `app.MapWebModules()`. It adds the `diagnostics:self` health check (tag `live`) and `/diagnostics/info`.
4. **`catalog routes`** — injects `EndpointDataSource` and lists the mapped HTTP routes without starting Kestrel.
5. **Kestrel health** — `app.MapWorkerKitHealth()` maps `/health`, `/health/live`, and `/health/ready`. `appsettings.json` keeps the library default (`SummaryOnly`); `appsettings.Development.json` sets `"Health": { "DetailMode": "Detailed" }`.

This project is a reference sample (`IsPackable=false`). See [doc/aspnetcore.md](../../doc/aspnetcore.md).

## Program.cs

```csharp
var builder = WorkerWebHost.CreateBuilder(args);
builder.AddWorkerKitWebHost(args, static options =>
{
    options.Identity = WorkerAppIdentity.Create(
        typeof(Program).Assembly,
        name: "AspNetCoreHost",
        serviceName: "WorkerKitAspNetCoreHost",
        envPrefix: "ASPNETCOREHOST");
});

builder.AddCatalogModule();
builder.AddWebModule<DiagnosticsWebModule>();

var app = builder.Build();

app.MapWorkerKitHealth();
app.MapCatalogEndpoints();
app.MapWebModules();

return await app.RunWorkerKitAsync();
```

## CLI (PowerShell)

```powershell
dotnet run --project samples/AspNetCoreHost -- --help
dotnet run --project samples/AspNetCoreHost -- modules --json
dotnet run --project samples/AspNetCoreHost -- check-config
dotnet run --project samples/AspNetCoreHost -- catalog routes
dotnet run --project samples/AspNetCoreHost -- catalog routes --json
```

## Run the web host (PowerShell)

The launch profile passes `run` and sets `ASPNETCORE_ENVIRONMENT=Development`, so `/health` returns detailed `entries` locally:

```powershell
dotnet run --project samples/AspNetCoreHost
```

Without the launch profile, pass `run` yourself:

```powershell
dotnet run --project samples/AspNetCoreHost --no-launch-profile -- run --urls http://localhost:5080
```

Probe the endpoints from another terminal:

```powershell
Invoke-RestMethod http://localhost:5080/health
Invoke-RestMethod http://localhost:5080/health/live
Invoke-RestMethod http://localhost:5080/health/ready
Invoke-RestMethod http://localhost:5080/catalog
Invoke-RestMethod http://localhost:5080/diagnostics/info
```

To see the default `SummaryOnly` response (`status`, `instance`, `version` only), run in Production:

```powershell
$env:ASPNETCORE_ENVIRONMENT = "Production"
dotnet run --project samples/AspNetCoreHost --no-launch-profile -- run --urls http://localhost:5080
```
