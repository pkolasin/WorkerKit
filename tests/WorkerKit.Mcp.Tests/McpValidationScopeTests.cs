using Microsoft.Extensions.DependencyInjection;
using WorkerKit.Abstractions.Commands;
using WorkerKit.Hosting;
using WorkerKit.Hosting.Cli;
using WorkerKit.Mcp;

namespace WorkerKit.Mcp.Tests;

/// <summary>
/// <c>mcp serve</c> follows the default of <see cref="IWorkerCommand.ValidateOptions"/> and starts
/// even when startup validation of an unrelated part of the host fails.
/// </summary>
public sealed class McpValidationScopeTests
{
    [Fact]
    public async Task Mcp_serve_starts_when_unrelated_startup_validation_fails()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"wk-mcp-scope-{Guid.NewGuid():N}"[..26]);
        Directory.CreateDirectory(directory);
        try
        {
            var app = WorkerApp.CreateBuilder<McpValidationScopeTests>(["mcp", "serve", "--instance-dir", directory]);
            app.UseOperatingSystemIntegration(false);
            app.ConfigureHost(host => host.Services.AddOptions<ModuleAOptions>()
                .Validate(options => !string.IsNullOrWhiteSpace(options.Required), "ModuleA:Required is required.")
                .ValidateOnStart());
            app.Commands.AddMcp();

            using var cts = new CancellationTokenSource();
            cts.Cancel();

            var code = await app.RunAsync(cts.Token);

            Assert.Equal(ExitCodes.Success, code);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Mcp_serve_uses_the_command_default_for_startup_validation()
    {
        var commands = WorkerCommands.Create([]);
        commands.AddMcp();

        var serve = commands.Catalog.Find("mcp", "serve");

        Assert.NotNull(serve);
        Assert.False(serve.ValidateOptions);
    }

    private sealed class ModuleAOptions
    {
        public string? Required { get; set; }
    }
}
