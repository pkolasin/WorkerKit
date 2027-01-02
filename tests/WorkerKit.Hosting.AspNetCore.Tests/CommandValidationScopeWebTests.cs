using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using WorkerKit.Abstractions.Commands;

namespace WorkerKit.Hosting.AspNetCore.Tests;

/// <summary>
/// In an ASP.NET Core host, custom CLI commands skip full startup validation by default.
/// <c>run</c> and <c>check-config</c> keep it.
/// </summary>
[Collection("Console")]
public sealed class CommandValidationScopeWebTests
{
    private const string Failure = "ModuleA:Required is required.";

    [Theory]
    [InlineData("b default", 0, false)]
    [InlineData("b opt-in", 1, true)]
    [InlineData("b reads-a", 1, true)]
    [InlineData("check-config", 1, true)]
    [InlineData("run", 1, true)]
    [InlineData("modules", 0, false)]
    public async Task Custom_commands_validate_only_the_options_they_use(string command, int expectedExitCode, bool expectFailureText)
    {
        using var dir = new TempInstanceDir();
        string[] args = [.. command.Split(' '), "--instance-dir", dir.Path];

        var builder = WorkerWebHost.CreateBuilder(args);
        builder.WebHost.UseUrls("http://127.0.0.1:99999");
        builder.AddWorkerKitWebHost(args, options => options.OperatingSystemIntegration = false);
        builder.Services.AddOptions<ModuleAOptions>()
            .Validate(options => !string.IsNullOrWhiteSpace(options.Required), Failure)
            .ValidateOnStart();
        builder.ConfigureWorkerCommands(commands =>
            commands.AddGroup("b", "Module B commands.", group =>
            {
                group.Add<DefaultCommand>();
                group.Add<OptInCommand>();
                group.Add<ReadsModuleACommand>();
            }));

        var app = builder.Build();

        var (exitCode, stdout, stderr) = await TestServerHelper.CaptureConsoleAsync(() => app.RunWorkerKitAsync());

        Assert.Equal(expectedExitCode, exitCode);
        if (expectFailureText)
        {
            Assert.Contains(Failure, stdout + stderr, StringComparison.Ordinal);
        }
        else
        {
            Assert.DoesNotContain(Failure, stdout + stderr, StringComparison.Ordinal);
        }
    }

    private sealed class ModuleAOptions
    {
        public string? Required { get; set; }
    }

    private sealed class DefaultCommand : IWorkerCommand
    {
        public static CommandSpec Spec { get; } = new("default", "Runs with the default validation.");

        public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
            => Task.FromResult(0);
    }

    private sealed class OptInCommand : IWorkerCommand
    {
        public static CommandSpec Spec { get; } = new("opt-in", "Requires valid host configuration.");

        public static bool ValidateOptions => true;

        public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
            => Task.FromResult(0);
    }

    private sealed class ReadsModuleACommand(IOptions<ModuleAOptions> options) : IWorkerCommand
    {
        public static CommandSpec Spec { get; } = new("reads-a", "Reads module A options.");

        public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
            => Task.FromResult(options.Value.Required is null ? 1 : 0);
    }
}
