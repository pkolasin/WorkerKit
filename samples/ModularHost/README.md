# WorkerKit ModularHost Sample

A standalone reference host demonstrating:

1. **`WorkerAppBuilder.UseHostBuilder`** — attaching the full WorkerKit CLI, instance, configuration, health, logging, telemetry, and MCP pipeline to any external `IHostApplicationBuilder` (such as `Host.CreateApplicationBuilder` or ASP.NET Core's `WebApplication.CreateBuilder`).
2. **Modular composition (`IWorkerModule` + `IWorkerModuleCatalog`)** — two self-contained modules (`IngestModule` and `AuditModule`), each registering its own validated options, `PeriodicWorker`, health check, and CLI/MCP commands.
3. **End-to-end MCP server setup** — stdio MCP server with all four built-in resources (`health`, `config`, `command-catalog`, `log-tail`), risk ceilings (`ReadOnly`, `Mutating` with `dry_run`, `Destructive` with mandatory `confirm: true`), client configuration, and an LLM agent prompt.
4. **Coexistence with JasperFx / Wolverine CLI** — keeping WorkerKit as the top-level operational CLI while delegating JasperFx tooling through a namespaced `fx` command.

This project is a reference sample (`IsPackable=false`) with zero external NuGet dependencies.

---

## 1. Modular Host Architecture

Each module implements WorkerKit's `IWorkerModule` and is registered with `app.AddModule<T>()`:

```csharp
public interface IWorkerModule
{
    string Name { get; }
    string? Description => null;
    void Configure(WorkerAppBuilder app);
}
```

`AddModule<T>()` records the module in the shared `IWorkerModuleCatalog` and then calls `Configure`. It is idempotent by module name (ignoring case): registering the same module twice skips the second call, so services, health checks, and commands are not added twice. The built-in `modules` command lists the catalog (`modules --json` writes it as JSON).

`AuditModule` also shows additive `AddGroup` (H-23): it opens the `audit` group for `audit summary` and reopens it for `audit purge`. Reopening an existing group adds to it instead of failing, and the first non-empty description wins.

| Module | Options | Worker & Health Check | Commands | MCP Tool & Risk |
| --- | --- | --- | --- | --- |
| `IngestModule` | `IngestOptions` (`Ingest`) | `IngestWorker` (`PeriodicWorker`), `IngestHealthCheck` | `ingest status`, `ingest replay` | `ingest_status` (`ReadOnly`), `ingest_replay` (`Mutating`, `dry_run`) |
| `AuditModule` | `AuditOptions` (`Audit`) | `AuditWorker` (`PeriodicWorker`), `AuditHealthCheck` | `audit summary`, `audit purge` | `audit_summary` (`ReadOnly`), `audit_purge` (`Destructive`, `confirm: true`) |

In `Program.cs`, WorkerKit attaches to `Host.CreateApplicationBuilder`:

```csharp
var app = WorkerApp.CreateBuilder<Program>(args, static options =>
{
    options.Name = "ModularHost";
    options.ServiceName = "WorkerKitModularHost";
    options.EnvPrefix = "MODULARHOST";
});

app.UseHostBuilder(Host.CreateApplicationBuilder, static b => b.Build());
app.AddModularHost(); // app.AddModule<IngestModule>(); app.AddModule<AuditModule>();

return await app.RunAsync();
```

### Quick CLI Smoke Test (PowerShell)

```powershell
dotnet run --project samples/ModularHost -- check-config
dotnet run --project samples/ModularHost -- modules
dotnet run --project samples/ModularHost -- modules --json
dotnet run --project samples/ModularHost -- ingest status --json
dotnet run --project samples/ModularHost -- ingest replay --count 2 --dry-run --json
dotnet run --project samples/ModularHost -- audit summary --json
dotnet run --project samples/ModularHost -- audit purge --older-than-days 30 --json
```

### Swapping to ASP.NET Core (`WebApplication.CreateBuilder`)

`WorkerKit.Hosting` has zero ASP.NET Core dependency. To run the same modules inside an ASP.NET Core host, swap the `UseHostBuilder` call, disable WorkerKit's built-in `HttpListener` (`HttpHealthListener = false`), and map endpoints inside `configureRunHost`:

```csharp
app.UseHostBuilder(
    WebApplication.CreateBuilder,
    static builder => builder.Build(),
    configureOptions: static options => options.HttpHealthListener = false,
    configureRunHost: static webApp =>
    {
        webApp.MapHealthChecks("/health");
        webApp.MapGet("/", () => Results.Ok(new { status = "running" }));
    });
```

How lifecycle isolation works:

- `run` creates the builder, applies WorkerKit setup, builds `WebApplication`, invokes `configureRunHost`, acquires `InstanceLock`, and runs `webApp.RunAsync(ct)`.
- `check-config`, `health`, `modules`, module `IWorkerCommand`s, and `mcp serve` build the host **without** calling `configureRunHost` and **without** calling `StartAsync()`, so Kestrel never binds a port during CLI or MCP invocations.
- `version` and `help` never call `createBuilder` at all.

---

## 2. End-to-End MCP Server Setup

`ModularHost` registers the stdio MCP server with all four built-in resources:

```csharp
app.Commands.AddMcp(static mcp =>
    mcp.Resources
        .AddHealth()
        .AddConfig()
        .AddCommandCatalog()
        .AddLogTail());
```

### Client Configuration (`mcp.json` for Cursor / Claude Desktop)

#### Option A: Running from source with `dotnet run`

```json
{
  "mcpServers": {
    "workerkit-modular-host": {
      "command": "dotnet",
      "args": [
        "run",
        "--project",
        "C:/path/to/WorkerKit/samples/ModularHost/WorkerKit.Samples.ModularHost.csproj",
        "--",
        "mcp",
        "serve"
      ],
      "env": {
        "Mcp__AllowedRisk": "ReadOnly"
      }
    }
  }
}
```

#### Option B: Running a published executable

```json
{
  "mcpServers": {
    "workerkit-modular-host": {
      "command": "C:/path/to/publish/WorkerKit.Samples.ModularHost.exe",
      "args": [
        "mcp",
        "serve",
        "--instance",
        "prod"
      ],
      "env": {
        "Mcp__AllowedRisk": "Mutating"
      }
    }
  }
}
```

### Raising the MCP Risk Ceiling (PowerShell)

By default, `Mcp:AllowedRisk` is `ReadOnly` (exposing `check_config`, `health`, `version`, `ingest_status`, and `audit_summary`). Raise the ceiling only when you want the agent to access mutating or destructive tools:

```powershell
# Allow Mutating tools (adds ingest_replay with dry_run support)
$env:Mcp__AllowedRisk = "Mutating"
dotnet run --project samples/ModularHost -- mcp serve

# Allow Destructive tools (adds audit_purge, which still requires confirm: true)
$env:Mcp__AllowedRisk = "Destructive"
dotnet run --project samples/ModularHost -- mcp serve
```

### Practical LLM Agent Prompt

Copy this prompt into Cursor or Claude Desktop when operating the host through MCP:

> You are connected to the `workerkit-modular-host` MCP server.
>
> 1. Start by inspecting the host state with read-only tools: call `ingest_status` and `audit_summary` (and check `check_config` if configuration looks unexpected). Summarize the current batch counters and retention policy.
> 2. If an ingest replay is needed, first run `ingest_replay` with `dry_run: true` and report the planned batch count. Only run `ingest_replay` with `dry_run: false` after reviewing the preview.
> 3. Never call `audit_purge` without first explaining to me how many entries are currently retained and what retention threshold you plan to use, and wait for my explicit confirmation before passing `confirm: true`.

---

## 3. Coexistence with JasperFx / Wolverine CLI

When a host uses Wolverine or Marten alongside WorkerKit, **WorkerKit owns the top-level operational CLI**:

- `run` (and default invocation with no arguments)
- `--instance` / `--instance-dir`
- `health`, `check-config`, `modules`, `version`, `help`
- Modular `IWorkerCommand`s (`ingest status`, `audit summary`, etc.)
- `mcp serve`

Keep JasperFx/Wolverine tooling isolated behind a dedicated, namespaced application-level bridge command (for example `myhost fx <args...>`) rather than letting `RunJasperFxCommands` take over the root CLI:

1. **Command properties**:
   - `OwnsStandardOutput => true` so JasperFx writes directly to standard output without WorkerKit's JSON envelope.
   - `ValidateOptions => false` so codegen or diagnostic commands can run even when runtime-only options are not populated.
   - **Do not call `.ForAgents(...)`** so the raw `fx` escape hatch is excluded from MCP.
2. **Block `fx run`**: reject `run` inside the bridge command and instruct operators to use the top-level `myhost run` command so `InstanceLock`, `configureRunHost`, and WorkerKit lifecycle hooks are never bypassed.
3. **Quiet discovery**: set `JasperFxEnvironment.QuietCommandDiscovery = true` so JasperFx does not pollute stdout/stderr during normal host startup or `--json` / `mcp serve` commands.
4. **Dev-time codegen flag**: when invoking `fx codegen ...` during development, set `DynamicCodeBuilder.WithinCodegenCommand = true` **before** `await app.RunAsync()` (for example by inspecting `args` at the top of `Program.Main` when `args` starts with `fx codegen`) so Wolverine/Marten skips runtime service startup while generating code.

### Sketch of the Application-Level Bridge

```csharp
// In Program.Main, before app.RunAsync():
JasperFxEnvironment.QuietCommandDiscovery = true;
if (args.Length >= 2
    && string.Equals(args[0], "fx", StringComparison.OrdinalIgnoreCase)
    && string.Equals(args[1], "codegen", StringComparison.OrdinalIgnoreCase))
{
    DynamicCodeBuilder.WithinCodegenCommand = true;
}

// Register the bridge command (intentionally without .ForAgents(...)):
app.Commands.Add<JasperFxBridgeCommand>();
```

Inside `JasperFxBridgeCommand`:

- Forward the remaining tokens (`<args...>`) to JasperFx's command executor.
- Reject `run` (exit non-zero with a message directing the caller to `myhost run`).
- Set `public static bool OwnsStandardOutput => true;` and `public static bool ValidateOptions => false;`.
