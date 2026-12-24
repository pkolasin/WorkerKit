using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WorkerKit.Abstractions.Commands;

namespace WorkerKit.Hosting.AspNetCore.Tests;

[Collection("Console")]
public sealed class CliLoggingTests
{
    [Theory]
    [InlineData("modules")]
    [InlineData("health")]
    [InlineData("check-config")]
    [InlineData("version")]
    [InlineData("catalog")]
    public async Task Json_cli_output_is_not_polluted_by_console_logs(string command)
    {
        using var dir = new TempInstanceDir();
        string[] args = [command, "--json", "--instance-dir", dir.Path];

        var (exitCode, stdout, _) = await TestServerHelper.CaptureConsoleAsync(async () =>
        {
            var app = await BuildAsync(args);
            return await app.RunWorkerKitAsync();
        });

        Assert.DoesNotContain("info:", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("Startup log line", stdout, StringComparison.Ordinal);
        var json = stdout.Trim();
        Assert.StartsWith("{", json, StringComparison.Ordinal);
        using var doc = JsonDocument.Parse(json);
        Assert.True(doc.RootElement.TryGetProperty("ok", out _));
        _ = exitCode;
    }

    [Fact]
    public async Task Cli_command_without_json_sends_console_logs_to_standard_error()
    {
        using var dir = new TempInstanceDir();
        string[] args = ["modules", "--instance-dir", dir.Path];

        var (_, stdout, stderr) = await TestServerHelper.CaptureConsoleAsync(async () =>
        {
            var app = await BuildAsync(args);
            return await app.RunWorkerKitAsync();
        });

        Assert.DoesNotContain("Startup log line", stdout, StringComparison.Ordinal);
        Assert.Contains("Startup log line", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cli_command_with_LogFile_Scope_Run_creates_no_log_file_or_lock()
    {
        using var dir = new TempInstanceDir();
        string[] args = ["modules", "--json", "--instance-dir", dir.Path];

        var (exitCode, _, _) = await TestServerHelper.CaptureConsoleAsync(async () =>
        {
            var app = await BuildAsync(args, scopeRun: true);
            return await app.RunWorkerKitAsync();
        });

        Assert.Equal(0, exitCode);
        AssertNoRunLogFiles(dir.Path);
    }

    [Fact]
    public async Task Custom_cli_command_with_LogFile_Scope_Run_creates_no_log_file_or_lock()
    {
        using var dir = new TempInstanceDir();
        string[] args = ["catalog", "--instance-dir", dir.Path];

        var (exitCode, _, _) = await TestServerHelper.CaptureConsoleAsync(async () =>
        {
            var app = await BuildAsync(args, scopeRun: true);
            return await app.RunWorkerKitAsync();
        });

        Assert.Equal(0, exitCode);
        AssertNoRunLogFiles(dir.Path);
    }

    [Fact]
    public async Task Run_with_LogFile_Scope_Run_creates_log_file()
    {
        using var dir = new TempInstanceDir();
        string[] args = ["run", "--instance-dir", dir.Path];

        var builder = WorkerWebHost.CreateBuilder(args);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        AddScopeRun(builder);
        builder.AddWorkerKitWebHost(args, options => options.OperatingSystemIntegration = false);
        var app = builder.Build();

        var (_, cts, runTask) = await TestServerHelper.StartEphemeralAsync(app);
        await TestServerHelper.StopAsync(cts, runTask);

        var logs = Path.Combine(dir.Path, "logs");
        Assert.True(Directory.Exists(logs), "Expected logs directory for run.");
        Assert.NotEmpty(Directory.GetFiles(logs, "worker-*.json"));
    }

    private static void AssertNoRunLogFiles(string instanceDir)
    {
        var logs = Path.Combine(instanceDir, "logs");
        if (!Directory.Exists(logs))
        {
            return;
        }

        Assert.Empty(Directory.GetFiles(logs, "worker-*.json"));
        Assert.Empty(Directory.GetFiles(logs, "worker-*.lock"));
    }

    private static void AddScopeRun(WebApplicationBuilder builder)
    {
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["LogFile:Enabled"] = "true",
            ["LogFile:Scope"] = "Run",
        });
    }

    private static async Task<WebApplication> BuildAsync(string[] args, bool scopeRun = false)
    {
        var builder = WorkerWebHost.CreateBuilder(args);
        builder.WebHost.UseUrls("http://127.0.0.1:99999");
        if (scopeRun)
        {
            AddScopeRun(builder);
        }

        builder.Logging.SetMinimumLevel(LogLevel.Information);
        builder.AddWorkerKitWebHost(args, options => options.OperatingSystemIntegration = false);
        builder.ConfigureWorkerCommands(commands => commands.Add<CatalogLogCommand>());
        builder.Services.AddHostedService<StartupLoggingService>();

        // Force a log line while the host is built, before any command runs.
        var app = builder.Build();
        app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Startup").LogInformation("Startup log line");
        await Task.Yield();
        return app;
    }

    private sealed class StartupLoggingService(ILogger<StartupLoggingService> logger) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            logger.LogInformation("Hosted service log line");
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}

public sealed class CatalogLogCommand(ILogger<CatalogLogCommand> logger) : IWorkerCommand
{
    public static CommandSpec Spec { get; } = new("catalog", "Writes a log line and a result.");

    public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
    {
        logger.LogInformation("Command log line");
        CommandOutputScope.Current?.WriteLine("catalog ok");
        return Task.FromResult(0);
    }
}
