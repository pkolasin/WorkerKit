using WorkerKit.Abstractions.Identity;
using WorkerKit.Hosting.Cli.Handlers;

namespace WorkerKit.Hosting.Cli.Commands;

internal static class VersionCommand
{
    public static Command Create(WorkerAppIdentity? identity, Option<bool> json)
    {
        ArgumentNullException.ThrowIfNull(json);
        var application = identity ?? AppIdentity.Current;
        var command = new Command("version", "Print the host version.");
        // Version is read from the entry assembly. Building the host would resolve the instance
        // and create its directories, which this command does not need.
        command.SetAction((parseResult, cancellationToken) => CommandPipeline.RunAsync(
            parseResult,
            json,
            cancellationToken,
            _ =>
            {
                var output = CommandOutputScope.Current
                    ?? throw new InvalidOperationException("Command output is not scoped.");
                return Task.FromResult(new VersionHandler(output).Execute(application));
            }));
        return command;
    }
}
