using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Hosting;
using WorkerKit.Abstractions.Commands;

namespace WorkerKit.Hosting.AspNetCore.Tests;

[Collection("Console")]
public sealed class WorkerWebHostRunAsyncTests
{
    private const string RegistrationFailure = "ConnectionStrings:ModuleA is required.";

    [Theory]
    [InlineData("--help")]
    [InlineData("modules")]
    [InlineData("b default")]
    [InlineData("check-config")]
    public async Task Build_failure_is_reported_with_exit_code_1(string command)
    {
        using var dir = new TempInstanceDir();
        string[] args = [.. command.Split(' '), "--instance-dir", dir.Path];

        var (exitCode, stdout, stderr) = await TestServerHelper.CaptureConsoleAsync(() =>
            WorkerWebHost.RunAsync(args, _ => throw new InvalidOperationException(RegistrationFailure)));

        Assert.Equal(1, exitCode);
        Assert.Contains("Host configuration failed: " + RegistrationFailure, stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Unhandled exception", stdout + stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Build_failure_with_json_writes_command_failed_document()
    {
        using var dir = new TempInstanceDir();
        string[] args = ["b", "default", "--json", "--instance-dir", dir.Path];

        var (exitCode, stdout, stderr) = await TestServerHelper.CaptureConsoleAsync(() =>
            WorkerWebHost.RunAsync(args, _ => throw new InvalidOperationException(RegistrationFailure)));

        Assert.Equal(1, exitCode);
        Assert.Equal(
            "{\"ok\":false,\"error\":{\"code\":\"command_failed\",\"message\":\"Host configuration failed: ConnectionStrings:ModuleA is required.\"}}",
            stdout.Trim());
        Assert.Equal(string.Empty, stderr.Trim());
    }

    [Fact]
    public async Task Null_application_from_build_is_reported_with_exit_code_1()
    {
        using var dir = new TempInstanceDir();
        string[] args = ["modules", "--instance-dir", dir.Path];

        var (exitCode, _, stderr) = await TestServerHelper.CaptureConsoleAsync(() =>
            WorkerWebHost.RunAsync(args, _ => null!));

        Assert.Equal(1, exitCode);
        Assert.Contains("Host configuration failed: The build delegate returned null.", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HostAbortedException_from_build_propagates()
    {
        using var dir = new TempInstanceDir();
        string[] args = ["modules", "--instance-dir", dir.Path];

        await Assert.ThrowsAsync<HostAbortedException>(() =>
            WorkerWebHost.RunAsync(args, _ => throw new HostAbortedException()));
    }

    [Theory]
    [InlineData("version", 0)]
    [InlineData("health", 2)]
    public async Task Version_and_health_run_before_build(string command, int expectedExitCode)
    {
        using var dir = new TempInstanceDir();
        string[] args = [command, "--instance-dir", dir.Path];
        var built = false;

        var (exitCode, _, _) = await TestServerHelper.CaptureConsoleAsync(() =>
            WorkerWebHost.RunAsync(args, _ =>
            {
                built = true;
                throw new InvalidOperationException(RegistrationFailure);
            }));

        Assert.Equal(expectedExitCode, exitCode);
        Assert.False(built);
    }

    [Fact]
    public async Task Successful_build_dispatches_the_selected_command()
    {
        using var dir = new TempInstanceDir();
        string[] args = ["b", "default", "--instance-dir", dir.Path];
        string[]? received = null;

        var (exitCode, stdout, _) = await TestServerHelper.CaptureConsoleAsync(() =>
            WorkerWebHost.RunAsync(args, original =>
            {
                received = original;
                var builder = WorkerWebHost.CreateBuilder(original);
                builder.AddWorkerKitWebHost(original, options => options.OperatingSystemIntegration = false);
                builder.ConfigureWorkerCommands(commands =>
                    commands.AddGroup("b", "Module B commands.", group => group.Add<DefaultCommand>()));
                return builder.Build();
            }));

        Assert.Equal(0, exitCode);
        Assert.Same(args, received);
        Assert.Contains("b default ran", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Null_arguments_throw()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => WorkerWebHost.RunAsync(null!, _ => null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => WorkerWebHost.RunAsync([], null!));
    }

    private sealed class DefaultCommand : IWorkerCommand
    {
        public static CommandSpec Spec { get; } = new("default", "Prints a marker.");

        public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
        {
            Console.WriteLine("b default ran");
            return Task.FromResult(0);
        }
    }
}
