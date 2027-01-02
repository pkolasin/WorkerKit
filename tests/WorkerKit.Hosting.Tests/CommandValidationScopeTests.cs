using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using WorkerKit.Abstractions.Commands;
using WorkerKit.Hosting.Cli;
using WorkerKit.Testing;

namespace WorkerKit.Hosting.Tests;

/// <summary>
/// Custom commands skip full startup validation by default and validate the options they resolve.
/// <c>run</c> and <c>check-config</c> keep full startup validation.
/// </summary>
public sealed class CommandValidationScopeTests
{
    private const string Failure = "ModuleA:Required is required.";

    private static WorkerAppTester CreateHost()
        => WorkerAppTester.Create<CommandValidationScopeTests>()
            .ConfigureApp(app =>
            {
                app.ConfigureHost(host => host.Services.AddOptions<ModuleAOptions>()
                    .Validate(options => !string.IsNullOrWhiteSpace(options.Required), Failure)
                    .ValidateOnStart());
                app.Commands.AddGroup("b", "Module B commands.", group =>
                {
                    group.Add<DefaultCommand>();
                    group.Add<OptInCommand>();
                    group.Add<ReadsModuleACommand>();
                });
            })
            .Build();

    [Fact]
    public async Task Custom_command_runs_when_unrelated_startup_validation_fails()
    {
        DefaultCommand.Executed = false;
        await using var tester = CreateHost();

        var result = await tester.RunCommandAsync("b", "default");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.True(DefaultCommand.Executed);
        Assert.DoesNotContain("Configuration is invalid", result.StandardOutput + result.StandardError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Custom_command_that_opts_in_fails_when_startup_validation_fails()
    {
        OptInCommand.Executed = false;
        await using var tester = CreateHost();

        var result = await tester.RunCommandAsync("b", "opt-in");

        Assert.Equal(ExitCodes.Error, result.ExitCode);
        Assert.False(OptInCommand.Executed);
        Assert.Contains(Failure, result.StandardOutput + result.StandardError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Custom_command_fails_when_it_resolves_invalid_options()
    {
        await using var tester = CreateHost();

        var result = await tester.RunCommandAsync("b", "reads-a", "--json");

        Assert.Equal(ExitCodes.Error, result.ExitCode);
        var json = result.ReadJson();
        Assert.False(json.Ok);
        Assert.Equal(CommandErrorCodes.InvalidConfiguration, json.ErrorCode);
        Assert.Contains(Failure, json.ErrorMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("check-config")]
    [InlineData("run")]
    public async Task Check_config_and_run_keep_full_startup_validation(string command)
    {
        await using var tester = CreateHost();

        var result = await tester.RunCommandAsync(command);

        Assert.Equal(ExitCodes.Error, result.ExitCode);
        if (command == "check-config")
        {
            // run reports startup validation failures through the host logger, which the tester does not capture.
            Assert.Contains(Failure, result.StandardOutput + result.StandardError, StringComparison.Ordinal);
        }
    }

    private sealed class ModuleAOptions
    {
        public string? Required { get; set; }
    }

    private sealed class DefaultCommand : IWorkerCommand
    {
        public static CommandSpec Spec { get; } = new("default", "Runs with the default validation.");

        public static bool Executed { get; set; }

        public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
        {
            Executed = true;
            return Task.FromResult(ExitCodes.Success);
        }
    }

    private sealed class OptInCommand : IWorkerCommand
    {
        public static CommandSpec Spec { get; } = new("opt-in", "Requires valid host configuration.");

        public static bool Executed { get; set; }

        public static bool ValidateOptions => true;

        public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
        {
            Executed = true;
            return Task.FromResult(ExitCodes.Success);
        }
    }

    private sealed class ReadsModuleACommand(IOptions<ModuleAOptions> options) : IWorkerCommand
    {
        public static CommandSpec Spec { get; } = new("reads-a", "Reads module A options.");

        public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
            => Task.FromResult(options.Value.Required is null ? ExitCodes.Error : ExitCodes.Success);
    }
}
