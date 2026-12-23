# WorkerKit.Samples.SerilogLogging

Standalone reference sample for `WorkerKit.Logging.Serilog`, demonstrating how to use Serilog with WorkerKit and wire additional Serilog sinks in code.

## When to use Serilog vs the built-in file provider

- **Stay on the built-in `WorkerKitFile` provider** (`WorkerKit.Hosting`) when console logging, daily rolling compact JSON (CLEF) files, and OpenTelemetry OTLP log export are all you need. It requires no extra packages.
- **Add `WorkerKit.Logging.Serilog`** when you need Serilog's sink ecosystem (such as Seq, PostgreSQL, SQL Server, SQLite, or a custom `ILogEventSink`), custom Serilog enrichers, or an existing `Serilog` configuration section.

## What this sample demonstrates

1. **Code-based custom sink (zero Docker, AOT-friendly):**
   `InMemoryEventBufferSink` implements `ILogEventSink` and is registered in `SerilogSampleAppExtensions.cs` via:
   ```csharp
   app.AddWorkerSerilog((services, cfg) =>
   {
       cfg.WriteTo.Sink(services.GetRequiredService<InMemoryEventBufferSink>());

       var seq = services.GetRequiredService<IOptions<SeqOptions>>().Value;
       if (!string.IsNullOrWhiteSpace(seq.ServerUrl))
       {
           cfg.WriteTo.Seq(
               serverUrl: seq.ServerUrl,
               apiKey: string.IsNullOrWhiteSpace(seq.ApiKey) ? null : seq.ApiKey);
       }
   });
   ```
   The callback runs after WorkerKit's default enrichers (`FromLogContext`, `Application`, `Instance`), default console and CLEF file sinks, `ReadFrom.Configuration`, and `ReadFrom.Services`.
2. **Optional external sink (`Serilog.Sinks.Seq`):**
   Referenced only by this sample project and disabled by default (`Seq:ServerUrl` is empty). When configured, every structured event is forwarded to Seq alongside the console, CLEF file, and OTLP pipeline.

## Quickstart (no Docker required)

Check resolved configuration and verify `writer=serilog`:

```powershell
dotnet run --project samples/SerilogLogging -- check-config
```

Run the `log-demo` command in text or JSON mode:

```powershell
dotnet run --project samples/SerilogLogging -- log-demo
dotnet run --project samples/SerilogLogging -- log-demo --json
```

Run the long-lived heartbeat worker (`Ctrl+C` to stop):

```powershell
dotnet run --project samples/SerilogLogging -- run
```

## Verifying `--json` / `stderr` routing and OTLP coexistence

- **Clean `stdout` on non-`run` commands:** When you run `log-demo --json`, `stdout` contains only the JSON envelope (`{"ok":true,"data":{...}}`), while Serilog's console sink writes log lines to `stderr`.
  - If you register an additional console sink inside your `AddWorkerSerilog` callback, check `ConsoleLogRouting.UseStandardError` and set `standardErrorFromLevel: LogEventLevel.Verbose` when it is `true`.
- **Single-export OTLP coexistence:** `WorkerKit.Logging.Serilog` calls `AddSerilog(..., writeToProviders: true)` so `WorkerKit.Hosting` continues to own OpenTelemetry log export. Set `OTEL_EXPORTER_OTLP_ENDPOINT` to export logs over OTLP once—do **not** add `Serilog.Sinks.OpenTelemetry`, which would duplicate every log entry.

## Optional: sending logs to a local Seq instance (Docker + PowerShell)

Start Seq in Docker:

```powershell
docker run --name workerkit-seq -d --restart unless-stopped -e ACCEPT_EULA=Y -p 5341:80 datalust/seq:latest
```

Point the sample at Seq using PowerShell environment variables:

```powershell
$env:Seq__ServerUrl="http://localhost:5341"
# Optional if your Seq instance requires an API key:
# $env:Seq__ApiKey="your-seq-api-key"

dotnet run --project samples/SerilogLogging -- log-demo --json
```

Open `http://localhost:5341` in a browser to inspect the structured events with `Application` and `Instance` properties attached. When finished, clear the variable:

```powershell
Remove-Item Env:Seq__ServerUrl
```
