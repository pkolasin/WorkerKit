using WorkerKit.Abstractions.Commands;
using WorkerKit.Testing;

namespace WorkerKit.Hosting.Tests;

public sealed class OwnsStandardOutputTests
{
    [Fact]
    public async Task A_command_that_owns_standard_output_ignores_json_and_does_not_write_it()
    {
        await using var tester = WorkerAppTester.Create<OwnsStandardOutputTests>()
            .ConfigureApp(app => app.Commands.Add<QuietCommand>())
            .Build();

        var capture = await tester.RunCommandAsync("quiet", "--json");

        Assert.Equal(0, capture.ExitCode);
        Assert.DoesNotContain("leak", capture.StandardOutput, StringComparison.Ordinal);
        Assert.DoesNotContain("{", capture.StandardOutput, StringComparison.Ordinal);
    }

    public sealed class QuietCommand(ICommandOutput output) : IWorkerCommand
    {
        public static bool OwnsStandardOutput => true;

        public static CommandSpec Spec { get; } = new("quiet", "Owns standard output.");

        public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(args);
            cancellationToken.ThrowIfCancellationRequested();
            output.WriteLine("leak");
            return Task.FromResult(0);
        }
    }
}
