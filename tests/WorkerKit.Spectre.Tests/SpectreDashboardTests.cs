using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;
using Spectre.Console;
using WorkerKit.Hosting.Health;
using WorkerKit.Samples.SpectreDashboard;
using WorkerKit.Testing;

namespace WorkerKit.Spectre.Tests;

public sealed class SpectreDashboardTests
{
    private const string AnsiEscapePrefix = "\u001b[";

    [Fact]
    public async Task Stdout_and_stderr_stay_isolated()
    {
        var capturedErr = new StringWriter();
        var previousErr = Console.Error;
        Console.SetError(capturedErr);
        try
        {
            await using var tester = WorkerAppTester.Create<SpectreDashboardTests>()
                .ConfigureApp(app => app.AddSpectreDashboardSample())
                .Build();

            var result = await tester.RunCommandAsync("dashboard", "--once");
            Assert.Equal(0, result.ExitCode);

            // Structured plain-text dashboard snapshot goes to stdout.
            Assert.Contains("mode=demo", result.StandardOutput, StringComparison.Ordinal);
            Assert.Contains("Health Checks:", result.StandardOutput, StringComparison.Ordinal);
            Assert.Contains("Live Metrics:", result.StandardOutput, StringComparison.Ordinal);
            Assert.Contains("Heartbeats:", result.StandardOutput, StringComparison.Ordinal);

            // ILogger entries stay isolated on stderr and never leak into stdout.
            Assert.DoesNotContain("Starting dashboard command", result.StandardOutput, StringComparison.Ordinal);
            Assert.DoesNotContain("Demo worker ingest-worker", result.StandardOutput, StringComparison.Ordinal);
            Assert.Contains("Starting dashboard command", capturedErr.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Console.SetError(previousErr);
        }
    }

    [Fact]
    public async Task Json_mode_outputs_valid_envelope_without_ansi()
    {
        await using var tester = WorkerAppTester.Create<SpectreDashboardTests>()
            .ConfigureApp(app => app.AddSpectreDashboardSample())
            .Build();

        var result = await tester.RunCommandAsync("dashboard", "--once", "--json");
        Assert.Equal(0, result.ExitCode);
        Assert.DoesNotContain(AnsiEscapePrefix, result.StandardOutput, StringComparison.Ordinal);

        using var doc = JsonDocument.Parse(result.StandardOutput);
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());

        var data = doc.RootElement.GetProperty("data");
        Assert.Equal("demo", data.GetProperty("mode").GetString());
        Assert.Equal("Healthy", data.GetProperty("overallStatus").GetString());
        Assert.Equal(0, data.GetProperty("exitCode").GetInt32());
        Assert.False(data.GetProperty("interactive").GetBoolean());

        var metrics = data.GetProperty("metrics");
        Assert.True(metrics.GetArrayLength() >= 2);
        foreach (var item in metrics.EnumerateArray())
        {
            Assert.True(item.GetProperty("iterations").GetInt64() >= 1);
            Assert.Equal(0, item.GetProperty("failedIterations").GetInt64());
        }

        Assert.True(data.GetProperty("healthChecks").GetArrayLength() >= 1);
        Assert.True(data.GetProperty("heartbeats").GetArrayLength() >= 2);
    }

    [Fact]
    public async Task Redirected_or_once_mode_exits_cleanly_without_ansi()
    {
        var narrowWriter = new StringWriter();
        IAnsiConsole CreateNarrowNoColorConsole()
        {
            var console = AnsiConsole.Create(new AnsiConsoleSettings
            {
                Ansi = AnsiSupport.No,
                ColorSystem = ColorSystemSupport.NoColors,
                Interactive = InteractionSupport.No,
                Out = new AnsiConsoleOutput(narrowWriter),
            });
            console.Profile.Width = 60;
            return console;
        }

        await using var tester = WorkerAppTester.Create<SpectreDashboardTests>()
            .ConfigureApp(app => app.AddSpectreDashboardSample(
                CreateNarrowNoColorConsole,
                isOutputRedirected: true,
                isNoColor: true))
            .Build();

        // Even without --once, redirected / NO_COLOR / non-interactive exits immediately with plain text and no ANSI.
        var result = await tester.RunCommandAsync("dashboard");
        Assert.Equal(0, result.ExitCode);
        Assert.DoesNotContain(AnsiEscapePrefix, result.StandardOutput, StringComparison.Ordinal);
        Assert.Contains("ingest-worker", result.StandardOutput, StringComparison.Ordinal);
        Assert.Contains("sync-worker", result.StandardOutput, StringComparison.Ordinal);

        // Verify BarChart is omitted at 60 columns and included at 100 columns.
        var sampleSnapshot = new DashboardSnapshot(
            AppName: "SpectreDashboard",
            InstanceName: "default",
            Mode: "demo",
            Timestamp: DateTimeOffset.UtcNow,
            UptimeSeconds: 1.0,
            RefreshMs: 500,
            OverallStatus: "Healthy",
            ExitCode: 0,
            Interactive: false,
            Inspect: null,
            HealthChecks: [new DashboardHealthEntry("self", "Healthy", 1.0, "ok")],
            Metrics: [new DashboardWorkerMetric("ingest-worker", 2, 0, 8, 1.5, 1.2, 10, DateTimeOffset.UtcNow)],
            Heartbeats: [new DashboardHeartbeatEntry("ingest-worker", DateTimeOffset.UtcNow, 350, 300350, 0, null)]);

        var narrowBuffer = new StringWriter();
        var narrowConsole = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Interactive = InteractionSupport.No,
            Enrichment = new ProfileEnrichment { UseDefaultEnrichers = false },
            Out = new AnsiConsoleOutput(narrowBuffer),
        });
        narrowConsole.Profile.Width = 60;
        narrowConsole.Write(DashboardRenderer.Render(sampleSnapshot, 60));
        Assert.DoesNotContain("Items Processed", narrowBuffer.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(AnsiEscapePrefix, narrowBuffer.ToString(), StringComparison.Ordinal);

        var wideBuffer = new StringWriter();
        var wideConsole = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Interactive = InteractionSupport.No,
            Enrichment = new ProfileEnrichment { UseDefaultEnrichers = false },
            Out = new AnsiConsoleOutput(wideBuffer),
        });
        wideConsole.Profile.Width = 100;
        wideConsole.Write(DashboardRenderer.Render(sampleSnapshot, 100));
        Assert.Contains("Items Processed", wideBuffer.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Live_mode_stops_cleanly_on_cancellation()
    {
        var liveBuffer = new LockedStringWriter();
        IAnsiConsole CreateInteractiveConsole()
        {
            var console = AnsiConsole.Create(new AnsiConsoleSettings
            {
                Ansi = AnsiSupport.Yes,
                ColorSystem = ColorSystemSupport.Standard,
                Interactive = InteractionSupport.Yes,
                Enrichment = new ProfileEnrichment { UseDefaultEnrichers = false },
                Out = new AnsiConsoleOutput(liveBuffer),
            });
            console.Profile.Width = 100;
            console.Profile.Height = 40;
            console.Profile.Capabilities.Interactive = true;
            console.Profile.Capabilities.Ansi = true;
            return console;
        }

        await using var tester = WorkerAppTester.Create<SpectreDashboardTests>()
            .ConfigureApp(app => app.AddSpectreDashboardSample(
                CreateInteractiveConsole,
                isOutputRedirected: false,
                isNoColor: false,
                isDumbTerminal: false))
            .Build();

        // 1) Verify live loop via WorkerAppTester with --duration. The duration starts before the first frame,
        // so it must be long enough for that frame under load.
        var result = await tester.RunCommandAsync(
            "dashboard", "--mode", "demo", "--refresh-ms", "100", "--duration", "2");

        Assert.Equal(0, result.ExitCode);
        var rendered = liveBuffer.ToString();
        Assert.Contains("WorkerKit Dashboard", rendered, StringComparison.Ordinal);
        Assert.Contains("ingest-worker", rendered, StringComparison.Ordinal);

        // 2) Verify external CancellationTokenSource cancellation (simulating Ctrl+C) via WorkerCommandRegistration.
        // Cancel only after the first frame is written, so a slow start cannot finish before anything is rendered.
        var directBuffer = new LockedStringWriter();
        await using var directTester = WorkerAppTester.Create<SpectreDashboardTests>()
            .ConfigureApp(app => app.AddSpectreDashboardSample(
                () =>
                {
                    var console = AnsiConsole.Create(new AnsiConsoleSettings
                    {
                        Ansi = AnsiSupport.Yes,
                        ColorSystem = ColorSystemSupport.Standard,
                        Interactive = InteractionSupport.Yes,
                        Enrichment = new ProfileEnrichment { UseDefaultEnrichers = false },
                        Out = new AnsiConsoleOutput(directBuffer),
                    });
                    console.Profile.Width = 100;
            console.Profile.Height = 40;
                    console.Profile.Capabilities.Interactive = true;
            console.Profile.Capabilities.Ansi = true;
                    return console;
                },
                isOutputRedirected: false,
                isNoColor: false,
                isDumbTerminal: false))
            .Build();

        using var cts = new CancellationTokenSource();
        var run = directTester.Commands
            .Parse(["dashboard", "--mode", "demo", "--refresh-ms", "100"])
            .InvokeAsync(cancellationToken: cts.Token);
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!directBuffer.ToString().Contains("WorkerKit Dashboard", StringComparison.Ordinal)
            && !run.IsCompleted
            && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }

        cts.Cancel();
        var exitCode = await run;
        Assert.Equal(0, exitCode);
        Assert.Contains("WorkerKit Dashboard", directBuffer.ToString(), StringComparison.Ordinal);
    }


    [Fact]
    public async Task Live_mode_suppresses_demo_worker_logs_on_stderr_and_clears_screen()
    {
        var liveBuffer = new StringWriter();
        var capturedErr = new StringWriter();
        var previousErr = Console.Error;
        Console.SetError(capturedErr);
        try
        {
            await using var tester = WorkerAppTester.Create<SpectreDashboardTests>()
                .ConfigureApp(app => app.AddSpectreDashboardSample(
                    () =>
                    {
                        var console = AnsiConsole.Create(new AnsiConsoleSettings
                        {
                            Ansi = AnsiSupport.Yes,
                            ColorSystem = ColorSystemSupport.Standard,
                            Interactive = InteractionSupport.Yes,
                            Out = new AnsiConsoleOutput(liveBuffer),
                        });
                        console.Profile.Width = 100;
            console.Profile.Height = 40;
                        console.Profile.Capabilities.Interactive = true;
            console.Profile.Capabilities.Ansi = true;
                        return console;
                    },
                    isOutputRedirected: false,
                    isNoColor: false,
                    isDumbTerminal: false))
                .Build();

            // Run long enough for both demo workers (350ms and 500ms) to execute multiple live cycles.
            var result = await tester.RunCommandAsync(
                "dashboard", "--mode", "demo", "--refresh-ms", "100", "--duration", "0.9");

            Assert.Equal(0, result.ExitCode);

            var rendered = liveBuffer.ToString();
            Assert.Contains("WorkerKit Dashboard", rendered, StringComparison.Ordinal);
            Assert.Contains("\u001b[2J", rendered, StringComparison.Ordinal);

            var errText = capturedErr.ToString();
            // Pre-live startup and initial RunIterationAsync (cycle 1) still log to stderr.
            Assert.Contains("Starting dashboard command", errText, StringComparison.Ordinal);
            // Subsequent background ticks during Live are suppressed by IConsoleLogControl.Suppress().
            Assert.DoesNotContain("cycle 2", errText, StringComparison.Ordinal);
            Assert.DoesNotContain("cycle 3", errText, StringComparison.Ordinal);
        }
        finally
        {
            Console.SetError(previousErr);
        }
    }

    [Theory]
    [InlineData("Healthy", 0, 0)]
    [InlineData("Unhealthy", 0, HealthExitCodes.Unhealthy)]
    [InlineData("Missing", 0, HealthExitCodes.Missing)]
    [InlineData("Stale", 3600, HealthExitCodes.Stale)]
    public async Task Inspect_mode_evaluates_health_json_and_exit_codes(
        string scenario,
        int ageSeconds,
        int expectedExitCode)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"workerkit-spectre-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            await using var tester = WorkerAppTester.Create<SpectreDashboardTests>()
                .ConfigureApp(app => app.AddSpectreDashboardSample())
                .Build();

            var healthPath = Path.Combine(tempDir, "health.json");
            if (scenario != "Missing")
            {
                var now = tester.Services.GetRequiredService<TimeProvider>().GetUtcNow();
                var status = scenario == "Stale" ? "Healthy" : scenario;
                var timestamp = now.AddSeconds(-ageSeconds).ToString("O");
                var json = $$"""
                {
                  "status": "{{status}}",
                  "timestamp": "{{timestamp}}",
                  "publisherPeriodSeconds": 30,
                  "instance": "inspected-instance",
                  "version": "1.0.0",
                  "entries": [
                    {
                      "name": "self",
                      "status": "{{status}}",
                      "description": "synthetic test check",
                      "duration": "00:00:00.0020000"
                    }
                  ]
                }
                """;
                await File.WriteAllTextAsync(healthPath, json);
            }

            // Plain-text inspect mode
            var textResult = await tester.RunCommandAsync(
                "dashboard", "--mode", "inspect", "--once", "--health-file", healthPath);
            Assert.Equal(expectedExitCode, textResult.ExitCode);
            Assert.DoesNotContain(AnsiEscapePrefix, textResult.StandardOutput, StringComparison.Ordinal);
            Assert.Contains("Inspect:", textResult.StandardOutput, StringComparison.Ordinal);

            // JSON inspect mode
            var jsonResult = await tester.RunCommandAsync(
                "dashboard", "--mode", "inspect", "--once", "--health-file", healthPath, "--json");
            Assert.Equal(expectedExitCode, jsonResult.ExitCode);
            Assert.DoesNotContain(AnsiEscapePrefix, jsonResult.StandardOutput, StringComparison.Ordinal);

            using var doc = JsonDocument.Parse(jsonResult.StandardOutput);
            var ok = doc.RootElement.GetProperty("ok").GetBoolean();
            if (expectedExitCode == HealthExitCodes.Ok)
            {
                Assert.True(ok);
                var data = doc.RootElement.GetProperty("data");
                Assert.Equal("inspect", data.GetProperty("mode").GetString());
                Assert.Equal("Healthy", data.GetProperty("overallStatus").GetString());
            }
            else
            {
                Assert.False(ok);
                Assert.True(doc.RootElement.TryGetProperty("error", out _));
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void Production_packages_do_not_reference_Spectre_Console()
    {
        var repoRoot = FindRepoRoot();
        var srcDir = Path.Combine(repoRoot, "src");
        var csprojFiles = Directory.GetFiles(srcDir, "*.csproj", SearchOption.AllDirectories);
        Assert.NotEmpty(csprojFiles);

        foreach (var file in csprojFiles)
        {
            var content = File.ReadAllText(file);
            Assert.DoesNotContain("Spectre.Console", content, StringComparison.OrdinalIgnoreCase);
        }

        var packagesProps = File.ReadAllText(Path.Combine(repoRoot, "Directory.Packages.props"));
        Assert.DoesNotContain("Spectre.Console.Cli", packagesProps, StringComparison.OrdinalIgnoreCase);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "WorkerKit.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not locate WorkerKit.sln above test output directory.");
    }
}

file sealed class LockedStringWriter : StringWriter
{
    private readonly object _gate = new();

    public override void Write(char value)
    {
        lock (_gate)
        {
            base.Write(value);
        }
    }

    public override void Write(string? value)
    {
        lock (_gate)
        {
            base.Write(value);
        }
    }

    public override void Write(char[] buffer, int index, int count)
    {
        lock (_gate)
        {
            base.Write(buffer, index, count);
        }
    }

    public override void Write(ReadOnlySpan<char> buffer)
    {
        lock (_gate)
        {
            base.Write(buffer);
        }
    }

    public override string ToString()
    {
        lock (_gate)
        {
            return base.ToString();
        }
    }
}
