using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using WorkerKit.Abstractions.Instances;

namespace WorkerKit.Hosting.AspNetCore.Tests;

[Collection("Console")]
public sealed class CliBeforeKestrelTests
{
    [Theory]
    [InlineData("version")]
    [InlineData("help")]
    [InlineData("check-config")]
    [InlineData("modules")]
    public async Task BuiltIn_cli_commands_run_without_InstanceLock_or_Kestrel(string command)
    {
        using var dir = new TempInstanceDir();
        string[] args = [command, "--json", "--instance-dir", dir.Path];

        var builder = WorkerWebHost.CreateBuilder(args);
        // Intentionally invalid port to prove Kestrel is never started for CLI commands.
        builder.WebHost.UseUrls("http://127.0.0.1:99999");
        builder.AddWorkerKitWebHost(args, options => options.OperatingSystemIntegration = false);
        builder.RegisterWorkerModule("sample-mod", "Sample module");

        var app = builder.Build();

        // Hold InstanceLock before invoking CLI to prove CLI commands do not acquire it.
        var instance = app.Services.GetRequiredService<IInstanceContext>();
        using var heldLock = InstanceLock.Acquire(instance);

        var (exitCode, stdout, _) = await TestServerHelper.CaptureConsoleAsync(() => app.RunWorkerKitAsync());

        Assert.Equal(0, exitCode);
        using var doc = JsonDocument.Parse(stdout);
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task Health_cli_command_runs_without_InstanceLock_or_Kestrel()
    {
        using var dir = new TempInstanceDir();
        string[] args = ["health", "--json", "--instance-dir", dir.Path];

        var builder = WorkerWebHost.CreateBuilder(args);
        builder.WebHost.UseUrls("http://127.0.0.1:99999");
        builder.AddWorkerKitWebHost(args, options => options.OperatingSystemIntegration = false);

        var app = builder.Build();
        var instance = app.Services.GetRequiredService<IInstanceContext>();
        using var heldLock = InstanceLock.Acquire(instance);

        var (exitCode, stdout, _) = await TestServerHelper.CaptureConsoleAsync(() => app.RunWorkerKitAsync());

        // health.json does not exist yet -> exit code 2 (missing), NOT lock failure or Kestrel failure.
        Assert.Equal(2, exitCode);
        using var doc = JsonDocument.Parse(stdout);
        Assert.False(doc.RootElement.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task Custom_cli_command_inspects_EndpointDataSource_without_starting_Kestrel()
    {
        using var dir = new TempInstanceDir();
        string[] args = ["bff", "list-routes", "--instance-dir", dir.Path];

        var builder = WorkerWebHost.CreateBuilder(args);
        builder.WebHost.UseUrls("http://127.0.0.1:99999");
        builder.AddWorkerKitWebHost(args, options => options.OperatingSystemIntegration = false);
        builder.ConfigureWorkerCommands(commands =>
            commands.AddGroup("bff", "BFF utilities", group => group.Add<ListRoutesCommand>()));

        var app = builder.Build();
        app.MapGet("/api/items", () => "ok");
        app.MapGet("/ping", () => "pong");

        var (exitCode, stdout, _) = await TestServerHelper.CaptureConsoleAsync(() => app.RunWorkerKitAsync());

        Assert.Equal(0, exitCode);
        Assert.Contains("/api/items", stdout, StringComparison.Ordinal);
        Assert.Contains("/ping", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_mode_acquires_lock_serves_HTTP_writes_health_json_and_releases_lock_on_shutdown()
    {
        using var dir = new TempInstanceDir();
        string[] args = ["run", "--instance-dir", dir.Path];

        var builder = WorkerWebHost.CreateBuilder(args);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Health:PublisherPeriodSeconds"] = "1",
        });
        builder.AddWorkerKitWebHost(args, options => options.OperatingSystemIntegration = false);
        builder.Services.AddHealthChecks().AddCheck("web-ready", () => HealthCheckResult.Healthy(), tags: ["live", "ready"]);

        var app = builder.Build();
        var instance = app.Services.GetRequiredService<IInstanceContext>();
        app.MapWorkerKitHealth();
        app.MapGet("/ping", () => "pong");

        var (baseAddress, cts, runTask) = await TestServerHelper.StartEphemeralAsync(app);
        try
        {
            // InstanceLock must be held while Kestrel is running.
            Assert.Throws<InvalidOperationException>(() => InstanceLock.Acquire(instance));

            using var client = new HttpClient { BaseAddress = baseAddress };
            var ping = await client.GetAsync("/ping");
            Assert.Equal(HttpStatusCode.OK, ping.StatusCode);
            Assert.Equal("pong", await ping.Content.ReadAsStringAsync());

            var health = await client.GetAsync("/health");
            Assert.Equal(HttpStatusCode.OK, health.StatusCode);

            // Wait briefly for FileHealthCheckPublisher to write health.json.
            var healthJsonPath = Path.Combine(instance.InstanceDirectory, "health.json");
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!File.Exists(healthJsonPath) && DateTime.UtcNow < deadline)
            {
                await Task.Delay(100);
            }

            Assert.True(File.Exists(healthJsonPath), "Expected FileHealthCheckPublisher to write health.json.");
        }
        finally
        {
            var exitCode = await TestServerHelper.StopAsync(cts, runTask);
            Assert.Equal(0, exitCode);
        }

        // InstanceLock must be released after shutdown.
        using var reacquired = InstanceLock.Acquire(instance);
        Assert.NotNull(reacquired);
    }

    [Fact]
    public async Task Run_mode_fails_fast_on_duplicate_health_check_names()
    {
        using var dir = new TempInstanceDir();
        string[] args = ["run", "--instance-dir", dir.Path];

        var builder = WorkerWebHost.CreateBuilder(args);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.AddWorkerKitWebHost(args, options => options.OperatingSystemIntegration = false);
        builder.Services.AddHealthChecks()
            .AddCheck("dup-check", () => HealthCheckResult.Healthy())
            .AddCheck("DUP-CHECK", () => HealthCheckResult.Healthy());

        var app = builder.Build();
        var (exitCode, _, stderr) = await TestServerHelper.CaptureConsoleAsync(() => app.RunWorkerKitAsync());

        Assert.Equal(1, exitCode);
        Assert.Contains("dup-check", stderr, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class ListRoutesCommand(EndpointDataSource endpoints, ICommandOutput output) : IWorkerCommand
    {
        public static CommandSpec Spec { get; } = new("list-routes", "Lists mapped ASP.NET Core route patterns.");

        public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
        {
            foreach (var route in endpoints.Endpoints.OfType<RouteEndpoint>())
            {
                output.WriteLine(route.RoutePattern.RawText ?? "");
            }

            return Task.FromResult(0);
        }
    }
}
