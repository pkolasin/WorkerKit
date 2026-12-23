using System.Diagnostics;
using System.Net;
using System.Text.Json;
using WorkerKit.Samples.AspNetCoreHost;

namespace WorkerKit.Samples.Tests;

/// <summary>
/// Runs the built <c>samples/AspNetCoreHost</c> executable as a child process, so the sample's own
/// content root (with its appsettings files) and <c>ASPNETCORE_ENVIRONMENT</c> are exercised as shipped.
/// </summary>
public sealed class AspNetCoreHostSampleTests
{
    private static readonly string SampleDirectory =
        Path.GetDirectoryName(typeof(Program).Assembly.Location)!;

    private static readonly string SampleAssembly =
        Path.Combine(SampleDirectory, "WorkerKit.Samples.AspNetCoreHost.dll");

    [Fact]
    public async Task Modules_json_lists_both_module_styles()
    {
        using var instance = new TempInstance();

        var result = await RunCliAsync(instance, "modules", "--json");

        Assert.Equal(0, result.ExitCode);
        using var doc = JsonDocument.Parse(result.StdOut);
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
        var modules = doc.RootElement.GetProperty("data").GetProperty("modules").EnumerateArray().ToArray();
        Assert.Equal(["catalog", "diagnostics"], modules.Select(static m => m.GetProperty("name").GetString()!).ToArray());
        Assert.Equal("catalog", Assert.Single(modules[0].GetProperty("commandGroups").EnumerateArray()).GetString());
        Assert.Equal("catalog:", Assert.Single(modules[0].GetProperty("healthCheckPrefixes").EnumerateArray()).GetString());
    }

    [Fact]
    public async Task Check_config_succeeds_with_default_settings()
    {
        using var instance = new TempInstance();

        var result = await RunCliAsync(instance, "check-config");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Configuration is valid.", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("Catalog:StoreName = memory", result.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Catalog_routes_lists_mapped_endpoints_without_starting_kestrel()
    {
        using var instance = new TempInstance();

        var result = await RunCliAsync(instance, "catalog", "routes", "--json");

        Assert.Equal(0, result.ExitCode);
        using var doc = JsonDocument.Parse(result.StdOut);
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
        var patterns = doc.RootElement.GetProperty("data").GetProperty("routes")
            .EnumerateArray()
            .Select(static route => route.GetProperty("pattern").GetString()!)
            .ToArray();
        Assert.Contains("/catalog", patterns);
        Assert.Contains("/catalog/{id:int}", patterns);
        Assert.Contains("/diagnostics/info", patterns);
        Assert.Contains("/health", patterns);
        Assert.Contains("/health/live", patterns);
        Assert.Contains("/health/ready", patterns);
        Assert.DoesNotContain("/health/startup", patterns);

        // CLI commands neither start Kestrel nor acquire the instance lock.
        Assert.False(File.Exists(Path.Combine(instance.Path, ".lock")));
    }

    [Theory]
    [InlineData("Production", false)]
    [InlineData("Development", true)]
    public async Task Health_endpoints_respect_detail_mode_per_environment(string environment, bool detailed)
    {
        using var instance = new TempInstance();
        await using var host = await RunningHost.StartAsync(instance, environment);
        using var client = new HttpClient { BaseAddress = host.BaseAddress };

        foreach (var path in new[] { "/health", "/health/live", "/health/ready" })
        {
            using var response = await client.GetAsync(path);
            var body = await response.Content.ReadAsStringAsync();

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var doc = JsonDocument.Parse(body);
            Assert.Equal("Healthy", doc.RootElement.GetProperty("status").GetString());
            Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("instance").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("version").GetString()));
            Assert.Equal(detailed, doc.RootElement.TryGetProperty("entries", out var entries));

            if (detailed && path == "/health")
            {
                Assert.True(entries.TryGetProperty("catalog:store", out _));
                Assert.True(entries.TryGetProperty("diagnostics:self", out _));
            }

            if (detailed && path == "/health/ready")
            {
                Assert.True(entries.TryGetProperty("catalog:store", out _));
                Assert.False(entries.TryGetProperty("diagnostics:self", out _));
            }
        }

        using var startup = await client.GetAsync("/health/startup");
        Assert.Equal(HttpStatusCode.NotFound, startup.StatusCode);

        using var catalog = await client.GetAsync("/catalog");
        Assert.Equal(HttpStatusCode.OK, catalog.StatusCode);
        using var diagnostics = await client.GetAsync("/diagnostics/info");
        Assert.Equal(HttpStatusCode.OK, diagnostics.StatusCode);
    }

    private static async Task<CliResult> RunCliAsync(TempInstance instance, params string[] args)
    {
        var startInfo = CreateStartInfo(instance, environment: null, args);
        using var process = Process.Start(startInfo)!;
        var stdOut = process.StandardOutput.ReadToEndAsync();
        var stdErr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await process.WaitForExitAsync(timeout.Token);
        return new CliResult(process.ExitCode, await stdOut, await stdErr);
    }

    private static ProcessStartInfo CreateStartInfo(TempInstance instance, string? environment, string[] args)
    {
        var startInfo = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = SampleDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add(SampleAssembly);
        foreach (var arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        startInfo.ArgumentList.Add("--instance-dir");
        startInfo.ArgumentList.Add(instance.Path);
        startInfo.Environment["ASPNETCORE_ENVIRONMENT"] = environment ?? "Production";
        startInfo.Environment["DOTNET_ENVIRONMENT"] = environment ?? "Production";
        return startInfo;
    }

    private sealed record CliResult(int ExitCode, string StdOut, string StdErr);

    private sealed class TempInstance : IDisposable
    {
        public TempInstance()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "wk-aspnet-sample-" + Guid.NewGuid().ToString("N")[..12]);
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                {
                    Directory.Delete(Path, recursive: true);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private sealed class RunningHost : IAsyncDisposable
    {
        private readonly Process _process;

        private RunningHost(Process process, Uri baseAddress)
        {
            _process = process;
            BaseAddress = baseAddress;
        }

        public Uri BaseAddress { get; }

        public static async Task<RunningHost> StartAsync(TempInstance instance, string environment)
        {
            var startInfo = CreateStartInfo(instance, environment, ["run", "--urls", "http://127.0.0.1:0"]);
            var process = Process.Start(startInfo)!;
            // Drain stderr so the child never blocks on a full pipe.
            _ = process.StandardError.ReadToEndAsync();

            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
            var log = new List<string>();
            while (DateTime.UtcNow < deadline)
            {
                if (process.HasExited)
                {
                    throw new InvalidOperationException(
                        $"Sample exited with {process.ExitCode} before listening.{Environment.NewLine}{await process.StandardError.ReadToEndAsync()}");
                }

                var line = await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(60));
                if (line is null)
                {
                    break;
                }

                log.Add(line);
                const string marker = "Now listening on: ";
                var index = line.IndexOf(marker, StringComparison.Ordinal);
                if (index >= 0)
                {
                    return new RunningHost(process, new Uri(line[(index + marker.Length)..].Trim()));
                }
            }

            process.Kill(entireProcessTree: true);
            throw new TimeoutException("Sample did not start listening: " + string.Join(Environment.NewLine, log));
        }

        public async ValueTask DisposeAsync()
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                await _process.WaitForExitAsync();
            }

            _process.Dispose();
        }
    }
}
