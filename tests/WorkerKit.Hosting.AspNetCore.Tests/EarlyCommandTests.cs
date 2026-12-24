using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using WorkerKit.Abstractions.Identity;

namespace WorkerKit.Hosting.AspNetCore.Tests;

[Collection("Console")]
public sealed class EarlyCommandTests
{
    private static readonly WorkerAppIdentity Identity = WorkerAppIdentity.Create(
        typeof(EarlyCommandTests).Assembly,
        name: "EarlyHost",
        serviceName: "EarlyHost",
        envPrefix: "EARLYHOST");

    [Theory]
    [InlineData("version")]
    [InlineData("--version")]
    public async Task Version_runs_before_the_application_is_built(string token)
    {
        var (early, stdout, _) = await CaptureAsync(() => WorkerWebHost.TryRunEarlyCommandAsync([token], Identity));

        Assert.Equal(0, early);
        Assert.Contains(typeof(EarlyCommandTests).Assembly.GetName().Name!, stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Version_json_writes_only_json()
    {
        var (early, stdout, _) = await CaptureAsync(() => WorkerWebHost.TryRunEarlyCommandAsync(["version", "--json"], Identity));

        Assert.Equal(0, early);
        using var doc = JsonDocument.Parse(stdout.Trim());
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(typeof(EarlyCommandTests).Assembly.GetName().Name, doc.RootElement.GetProperty("data").GetProperty("name").GetString());
    }

    [Fact]
    public async Task Health_reads_health_json_from_the_instance_directory_without_building_the_app()
    {
        using var dir = new TempInstanceDir();
        var missing = await CaptureAsync(() => WorkerWebHost.TryRunEarlyCommandAsync(["health", "--instance-dir", dir.Path], Identity));
        Assert.Equal(2, missing.Result);

        await File.WriteAllTextAsync(Path.Combine(dir.Path, "health.json"), JsonSerializer.Serialize(new
        {
            status = "Healthy",
            instance = "default",
            version = "1.0.0",
            timestamp = DateTimeOffset.UtcNow,
            publisherPeriodSeconds = 60,
            entries = Array.Empty<object>(),
        }));

        var healthy = await CaptureAsync(() => WorkerWebHost.TryRunEarlyCommandAsync(["health", "--json", "--instance-dir", dir.Path], Identity));
        Assert.Equal(0, healthy.Result);
        using var doc = JsonDocument.Parse(healthy.StdOut.Trim());
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());

        // Early health does not create instance directories.
        Assert.False(Directory.Exists(Path.Combine(dir.Path, "logs")));
    }

    [Theory]
    [InlineData()]
    [InlineData("run")]
    [InlineData("modules")]
    [InlineData("check-config")]
    [InlineData("help")]
    [InlineData("--help")]
    [InlineData("modules", "--help")]
    [InlineData("catalog")]
    public async Task Other_commands_return_null(params string[] args)
    {
        var early = await WorkerWebHost.TryRunEarlyCommandAsync(args, Identity);
        Assert.Null(early);
    }

    [Fact]
    public async Task Early_commands_do_not_run_application_service_registrations()
    {
        using var dir = new TempInstanceDir();
        string[] args = ["health", "--instance-dir", dir.Path];

        // Application startup code that fails, such as missing certificates, never runs for early commands.
        var early = await WorkerWebHost.TryRunEarlyCommandAsync(args, Identity);
        Assert.Equal(2, early);

        var builder = WorkerWebHost.CreateBuilder(args);
        builder.AddWorkerKitWebHost(args, options => options.OperatingSystemIntegration = false);
        builder.Services.AddSingleton(_ => new FailingStartup());
        var app = builder.Build();
        Assert.Throws<InvalidOperationException>(() => app.Services.GetRequiredService<FailingStartup>());
        await app.DisposeAsync();
    }

    private sealed class FailingStartup
    {
        public FailingStartup() => throw new InvalidOperationException("Certificates are not configured.");
    }

    private static async Task<(int? Result, string StdOut, string StdErr)> CaptureAsync(Func<Task<int?>> action)
    {
        int? result = null;
        var (_, stdout, stderr) = await TestServerHelper.CaptureConsoleAsync(async () =>
        {
            result = await action();
            return result ?? -1;
        });
        return (result, stdout, stderr);
    }
}
