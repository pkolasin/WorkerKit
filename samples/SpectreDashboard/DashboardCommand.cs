using Spectre.Console;
using WorkerKit.Abstractions.Commands;
using WorkerKit.Abstractions.Identity;
using WorkerKit.Abstractions.Instances;
using WorkerKit.Abstractions.Options;
using WorkerKit.Abstractions.Workers;
using WorkerKit.Hosting.Cli;
using WorkerKit.Hosting.Health;
using WorkerKit.Hosting.Telemetry;

namespace WorkerKit.Samples.SpectreDashboard;

/// <summary>
/// Renders a live Spectre.Console dashboard (or plain-text / JSON snapshot) of WorkerKit health,
/// <see cref="WorkerTelemetry"/> metrics, and <see cref="IWorkerHeartbeat"/> snapshots.
/// </summary>
public sealed class DashboardCommand(
    WorkerAppIdentity identity,
    IInstanceContext instance,
    HealthCheckService healthChecks,
    IWorkerHeartbeat heartbeat,
    IOptionsMonitor<HealthOptions> healthOptions,
    TimeProvider time,
    ILogger<DashboardCommand> logger,
    ICommandOutput output,
    IConsoleLogControl consoleLogControl,
    IDashboardConsoleFactory consoleFactory,
    IHttpClientFactory httpClientFactory,
    IServiceProvider services) : IWorkerCommand
{
    public const int MinRefreshMs = 100;
    public const int MaxRefreshMs = 60_000;

    private static readonly CommandOption<string> ModeOption = new(
        "--mode",
        "Dashboard mode: demo (in-process workers + telemetry) or inspect (external health.json or loopback URL).")
    {
        DefaultValue = "demo",
    };

    private static readonly CommandOption<int> RefreshMsOption = new(
        "--refresh-ms",
        "Refresh interval in milliseconds (100..60000).")
    {
        DefaultValue = 500,
    };

    private static readonly CommandOption<bool> OnceOption = new(
        "--once",
        "Capture a single snapshot and exit without live rendering.");

    private static readonly CommandOption<double> DurationOption = new(
        "--duration",
        "Automatically exit live mode after the given number of seconds.");

    private static readonly CommandOption<string> HealthFileOption = new(
        "--health-file",
        "Path to an external worker's health.json file (used with --mode inspect).");

    private static readonly CommandOption<string> UrlOption = new(
        "--url",
        "Loopback HTTP/HTTPS health endpoint URL (used with --mode inspect).");

    public static CommandSpec Spec { get; } = new(
        "dashboard",
        "Show a live Spectre.Console dashboard or snapshot for WorkerKit health, metrics, and heartbeats.")
    {
        ModeOption,
        RefreshMsOption,
        OnceOption,
        DurationOption,
        HealthFileOption,
        UrlOption,
    };

    public static bool EnableTelemetry => true;

    public static bool OwnsStandardOutput => false;

    public async Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
    {
        var mode = (args.Get(ModeOption) ?? "demo").Trim().ToLowerInvariant();
        if (mode is not ("demo" or "inspect"))
        {
            output.WriteError($"Invalid --mode '{mode}'. Expected 'demo' or 'inspect'.");
            return 1;
        }

        var refreshMs = args.Get(RefreshMsOption);
        if (refreshMs is < MinRefreshMs or > MaxRefreshMs)
        {
            output.WriteError($"Invalid --refresh-ms '{refreshMs}'. Expected a value between {MinRefreshMs} and {MaxRefreshMs}.");
            return 1;
        }

        var once = args.Get(OnceOption);
        double? durationSeconds = args.IsSet(DurationOption) ? args.Get(DurationOption) : null;
        if (durationSeconds is <= 0)
        {
            output.WriteError("Invalid --duration. Expected a positive number of seconds.");
            return 1;
        }

        var healthFile = args.IsSet(HealthFileOption) ? args.Get(HealthFileOption) : null;
        var urlText = args.IsSet(UrlOption) ? args.Get(UrlOption) : null;
        if (!string.IsNullOrWhiteSpace(healthFile) && !string.IsNullOrWhiteSpace(urlText))
        {
            output.WriteError("Specify either --health-file or --url, not both.");
            return 1;
        }

        Uri? inspectUri = null;
        if (!string.IsNullOrWhiteSpace(urlText))
        {
            if (!Uri.TryCreate(urlText, UriKind.Absolute, out inspectUri)
                || (inspectUri.Scheme != Uri.UriSchemeHttp && inspectUri.Scheme != Uri.UriSchemeHttps)
                || !inspectUri.IsLoopback)
            {
                output.WriteError($"Invalid --url '{urlText}'. Expected an absolute loopback http:// or https:// URI.");
                return 1;
            }
        }

        var started = Stopwatch.StartNew();
        logger.LogInformation("Starting dashboard command in {Mode} mode (refresh={RefreshMs}ms, once={Once})", mode, refreshMs, once);

        var console = consoleFactory.Create();
        var canLive = !output.IsJson
            && !once
            && !consoleFactory.IsOutputRedirected
            && !consoleFactory.IsNoColor
            && !consoleFactory.IsDumbTerminal
            && console.Profile.Capabilities.Interactive;

        if (mode == "demo")
        {
            return await RunDemoModeAsync(console, canLive, refreshMs, durationSeconds, started, cancellationToken);
        }

        return await RunInspectModeAsync(console, canLive, refreshMs, durationSeconds, healthFile, inspectUri, started, cancellationToken);
    }

    private async Task<int> RunDemoModeAsync(
        IAnsiConsole console,
        bool canLive,
        int refreshMs,
        double? durationSeconds,
        Stopwatch started,
        CancellationToken cancellationToken)
    {
        var telemetry = services.GetRequiredService<WorkerTelemetry>();
        var ingestWorker = services.GetRequiredService<IngestDemoWorker>();
        var syncWorker = services.GetRequiredService<SyncDemoWorker>();

        using var metrics = new DashboardMetricsCollector();
        using var workerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        // Run one immediate iteration of each worker so --once and the first live frame have real telemetry.
        await ingestWorker.RunIterationAsync(workerCts.Token);
        await syncWorker.RunIterationAsync(workerCts.Token);

        if (!canLive)
        {
            var snapshot = await CaptureDemoSnapshotAsync(telemetry, metrics, refreshMs, started, interactive: false, cancellationToken);
            WriteSingleSnapshot(snapshot);
            return snapshot.ExitCode;
        }

        // Suppress console logging while Spectre.Console Live owns the interactive terminal (file and OTLP logs stay active).
        using var consoleSuppression = consoleLogControl.Suppress();
        await ingestWorker.StartAsync(workerCts.Token);
        await syncWorker.StartAsync(workerCts.Token);
        try
        {
            using var loopCts = CreateLoopTokenSource(durationSeconds, cancellationToken);
            var initial = await CaptureDemoSnapshotAsync(telemetry, metrics, refreshMs, started, interactive: true, loopCts.Token);

            try
            {
                console.Clear();
                await console.Live(DashboardRenderer.Render(initial, console.Profile.Width, console.Profile.Height))
                    .AutoClear(false)
                    .Overflow(VerticalOverflow.Ellipsis)
                    .StartAsync(async ctx =>
                    {
                        while (!loopCts.IsCancellationRequested)
                        {
                            await Task.Delay(refreshMs, loopCts.Token);
                            var next = await CaptureDemoSnapshotAsync(telemetry, metrics, refreshMs, started, interactive: true, loopCts.Token);
                            ctx.UpdateTarget(DashboardRenderer.Render(next, console.Profile.Width, console.Profile.Height));
                        }
                    });
            }
            catch (OperationCanceledException)
            {
                // Clean exit on Ctrl+C or --duration expiry.
            }

            return 0;
        }
        finally
        {
            await workerCts.CancelAsync();
            await ingestWorker.StopAsync(CancellationToken.None);
            await syncWorker.StopAsync(CancellationToken.None);
        }
    }

    private async Task<int> RunInspectModeAsync(
        IAnsiConsole console,
        bool canLive,
        int refreshMs,
        double? durationSeconds,
        string? healthFile,
        Uri? inspectUri,
        Stopwatch started,
        CancellationToken cancellationToken)
    {
        if (!canLive)
        {
            var snapshot = await CaptureInspectSnapshotAsync(healthFile, inspectUri, refreshMs, started, interactive: false, cancellationToken);
            WriteSingleSnapshot(snapshot);
            return snapshot.ExitCode;
        }

        using var consoleSuppression = consoleLogControl.Suppress();
        using var loopCts = CreateLoopTokenSource(durationSeconds, cancellationToken);
        var lastSnapshot = await CaptureInspectSnapshotAsync(healthFile, inspectUri, refreshMs, started, interactive: true, loopCts.Token);

        try
        {
            console.Clear();
            await console.Live(DashboardRenderer.Render(lastSnapshot, console.Profile.Width, console.Profile.Height))
                .AutoClear(false)
                .Overflow(VerticalOverflow.Ellipsis)
                .StartAsync(async ctx =>
                {
                    while (!loopCts.IsCancellationRequested)
                    {
                        await Task.Delay(refreshMs, loopCts.Token);
                        lastSnapshot = await CaptureInspectSnapshotAsync(healthFile, inspectUri, refreshMs, started, interactive: true, loopCts.Token);
                        ctx.UpdateTarget(DashboardRenderer.Render(lastSnapshot, console.Profile.Width, console.Profile.Height));
                    }
                });
        }
        catch (OperationCanceledException)
        {
            // Clean exit on Ctrl+C or --duration expiry.
        }

        return lastSnapshot.ExitCode;
    }

    private async Task<DashboardSnapshot> CaptureDemoSnapshotAsync(
        WorkerTelemetry telemetry,
        DashboardMetricsCollector metrics,
        int refreshMs,
        Stopwatch started,
        bool interactive,
        CancellationToken cancellationToken)
    {
        var report = await healthChecks.CheckHealthAsync(cancellationToken);
        telemetry.RecordHealth(report);

        var collected = metrics.Capture();
        var entries = report.Entries
            .OrderBy(static pair => pair.Key, StringComparer.Ordinal)
            .Select(static pair => new DashboardHealthEntry(
                Name: pair.Key,
                Status: pair.Value.Status.ToString(),
                DurationMs: Math.Round(pair.Value.Duration.TotalMilliseconds, 2),
                Description: pair.Value.Description))
            .ToArray();

        var heartbeats = heartbeat.Snapshot()
            .OrderBy(static item => item.Name, StringComparer.Ordinal)
            .Select(static item => new DashboardHeartbeatEntry(
                Worker: item.Name,
                LastSuccessUtc: item.LastSuccess,
                IntervalMs: item.Interval.TotalMilliseconds,
                GraceMs: item.Grace.TotalMilliseconds,
                ConsecutiveFailures: item.ConsecutiveFailures,
                LastError: item.LastError))
            .ToArray();

        var exitCode = report.Status == HealthStatus.Unhealthy ? HealthExitCodes.Unhealthy : HealthExitCodes.Ok;

        return new DashboardSnapshot(
            AppName: identity.Name,
            InstanceName: instance.InstanceName,
            Mode: "demo",
            Timestamp: time.GetUtcNow(),
            UptimeSeconds: Math.Round(started.Elapsed.TotalSeconds, 2),
            RefreshMs: refreshMs,
            OverallStatus: report.Status.ToString(),
            ExitCode: exitCode,
            Interactive: interactive,
            Inspect: null,
            HealthChecks: entries,
            Metrics: collected.Workers,
            Heartbeats: heartbeats);
    }

    private async Task<DashboardSnapshot> CaptureInspectSnapshotAsync(
        string? healthFile,
        Uri? inspectUri,
        int refreshMs,
        Stopwatch started,
        bool interactive,
        CancellationToken cancellationToken)
    {
        if (inspectUri is not null)
        {
            return await CaptureInspectUrlSnapshotAsync(inspectUri, refreshMs, started, interactive, cancellationToken);
        }

        var path = string.IsNullOrWhiteSpace(healthFile)
            ? HealthReportFile.GetPath(instance)
            : healthFile;

        var evaluation = HealthReportFile.Evaluate(path, healthOptions.CurrentValue, time.GetUtcNow());
        var doc = evaluation.Document;
        var entries = doc?.Entries
            .OrderBy(static entry => entry.Name, StringComparer.Ordinal)
            .Select(static entry => new DashboardHealthEntry(
                Name: entry.Name,
                Status: entry.Status,
                DurationMs: TimeSpan.TryParse(entry.Duration, CultureInfo.InvariantCulture, out var parsed)
                    ? Math.Round(parsed.TotalMilliseconds, 2)
                    : 0,
                Description: entry.Description))
            .ToArray() ?? [];

        var overallStatus = doc?.Status ?? evaluation.Kind.ToString();
        var inspectInfo = new DashboardInspectInfo(
            Source: path,
            Kind: evaluation.Kind.ToString(),
            AgeSeconds: Math.Round(evaluation.Age.TotalSeconds, 2),
            StaleAfterSeconds: Math.Round(evaluation.StaleAfter.TotalSeconds, 2),
            Message: evaluation.Message);

        return new DashboardSnapshot(
            AppName: identity.Name,
            InstanceName: doc?.Instance ?? instance.InstanceName,
            Mode: "inspect",
            Timestamp: time.GetUtcNow(),
            UptimeSeconds: Math.Round(started.Elapsed.TotalSeconds, 2),
            RefreshMs: refreshMs,
            OverallStatus: overallStatus,
            ExitCode: evaluation.ExitCode,
            Interactive: interactive,
            Inspect: inspectInfo,
            HealthChecks: entries,
            Metrics: [],
            Heartbeats: []);
    }

    private async Task<DashboardSnapshot> CaptureInspectUrlSnapshotAsync(
        Uri inspectUri,
        int refreshMs,
        Stopwatch started,
        bool interactive,
        CancellationToken cancellationToken)
    {
        try
        {
            var client = httpClientFactory.CreateClient(SpectreDashboardAppExtensions.InspectHttpClientName);
            using var response = await client.GetAsync(inspectUri, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);

            HealthReportFileDocument? doc = null;
            try
            {
                doc = JsonSerializer.Deserialize(body, DashboardJsonContext.Default.HealthReportFileDocument);
            }
            catch (JsonException)
            {
                // Non-standard payload; fall back to HTTP status code.
            }

            var status = doc?.Status ?? (response.IsSuccessStatusCode ? "Healthy" : "Unhealthy");
            var exitCode = string.Equals(status, "Healthy", StringComparison.OrdinalIgnoreCase)
                || string.Equals(status, "Degraded", StringComparison.OrdinalIgnoreCase)
                ? HealthExitCodes.Ok
                : HealthExitCodes.Unhealthy;

            var entries = doc?.Entries
                .OrderBy(static entry => entry.Name, StringComparer.Ordinal)
                .Select(static entry => new DashboardHealthEntry(
                    Name: entry.Name,
                    Status: entry.Status,
                    DurationMs: TimeSpan.TryParse(entry.Duration, CultureInfo.InvariantCulture, out var parsed)
                        ? Math.Round(parsed.TotalMilliseconds, 2)
                        : 0,
                    Description: entry.Description))
                .ToArray() ?? [];

            var inspectInfo = new DashboardInspectInfo(
                Source: inspectUri.ToString(),
                Kind: response.IsSuccessStatusCode ? "HttpOk" : $"Http{(int)response.StatusCode}",
                AgeSeconds: 0,
                StaleAfterSeconds: 0,
                Message: $"HTTP {(int)response.StatusCode} ({status}) from {inspectUri}");

            return new DashboardSnapshot(
                AppName: identity.Name,
                InstanceName: doc?.Instance ?? instance.InstanceName,
                Mode: "inspect",
                Timestamp: time.GetUtcNow(),
                UptimeSeconds: Math.Round(started.Elapsed.TotalSeconds, 2),
                RefreshMs: refreshMs,
                OverallStatus: status,
                ExitCode: exitCode,
                Interactive: interactive,
                Inspect: inspectInfo,
                HealthChecks: entries,
                Metrics: [],
                Heartbeats: []);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            var inspectInfo = new DashboardInspectInfo(
                Source: inspectUri.ToString(),
                Kind: "Unreadable",
                AgeSeconds: 0,
                StaleAfterSeconds: 0,
                Message: $"Failed to query {inspectUri}: {ex.Message}");

            return new DashboardSnapshot(
                AppName: identity.Name,
                InstanceName: instance.InstanceName,
                Mode: "inspect",
                Timestamp: time.GetUtcNow(),
                UptimeSeconds: Math.Round(started.Elapsed.TotalSeconds, 2),
                RefreshMs: refreshMs,
                OverallStatus: "Unreadable",
                ExitCode: HealthExitCodes.Unreadable,
                Interactive: interactive,
                Inspect: inspectInfo,
                HealthChecks: [],
                Metrics: [],
                Heartbeats: []);
        }
    }

    private void WriteSingleSnapshot(DashboardSnapshot snapshot)
    {
        if (output.IsJson)
        {
            if (snapshot.ExitCode == HealthExitCodes.Ok)
            {
                output.WriteResult(snapshot, DashboardJsonContext.Default.DashboardSnapshot);
            }
            else
            {
                output.WriteError(snapshot.Inspect?.Message ?? $"Dashboard reported status '{snapshot.OverallStatus}' (exit code {snapshot.ExitCode}).");
            }

            return;
        }

        output.WriteResult(snapshot, DashboardJsonContext.Default.DashboardSnapshot, DashboardRenderer.FormatPlainText);
    }

    private static CancellationTokenSource CreateLoopTokenSource(double? durationSeconds, CancellationToken cancellationToken)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (durationSeconds is { } seconds)
        {
            cts.CancelAfter(TimeSpan.FromSeconds(seconds));
        }

        return cts;
    }
}
