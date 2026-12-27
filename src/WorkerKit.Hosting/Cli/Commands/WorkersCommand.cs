using WorkerKit.Abstractions.Workers;
using WorkerKit.Hosting.Cli.Handlers;

namespace WorkerKit.Hosting.Cli.Commands;

internal static class WorkersCommand
{
    public static Command Create(WorkerHostPlan plan, Option<bool> json)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(json);
        var command = new Command(
            "workers",
            "Read live worker status over IPC (falling back to workers.json) or control a running worker. Exit 0 when Healthy or Degraded, 1 when Unhealthy, 2 when missing/unreachable, 3 when stale, and 4 when unreadable.");
        command.SetAction((parseResult, cancellationToken) => CommandPipeline.RunAsync(
            parseResult,
            json,
            cancellationToken,
            token => CommandHost.InvokeAsync(
                plan,
                (services, ct) =>
                {
                    var handler = services.GetRequiredService<WorkersHandler>();
                    return handler.ExecuteAsync(ct);
                },
                token,
                validate: false,
                enableTelemetry: false)));

        command.Subcommands.Add(CreateControlSubcommand("restart", "Restart a running, paused, or faulted worker over local IPC.", WorkerControlAction.Restart, plan, json));
        command.Subcommands.Add(CreateControlSubcommand("pause", "Request a cooperative pause for a running worker over local IPC.", WorkerControlAction.Pause, plan, json));
        command.Subcommands.Add(CreateControlSubcommand("resume", "Resume a paused worker over local IPC.", WorkerControlAction.Resume, plan, json));
        command.Subcommands.Add(CreateControlSubcommand("stop", "Stop a worker while keeping it registered so it can be started again.", WorkerControlAction.Stop, plan, json));
        command.Subcommands.Add(CreateControlSubcommand("start", "Start a stopped or faulted worker over local IPC.", WorkerControlAction.Start, plan, json));

        return command;
    }

    private static Command CreateControlSubcommand(
        string name,
        string description,
        WorkerControlAction action,
        WorkerHostPlan plan,
        Option<bool> json)
    {
        var subcommand = new Command(name, description);
        var workerArg = new Argument<string>("name")
        {
            Description = "Registered worker name.",
        };
        subcommand.Arguments.Add(workerArg);
        subcommand.SetAction((parseResult, cancellationToken) =>
        {
            var workerName = parseResult.GetValue(workerArg)!;
            return CommandPipeline.RunAsync(
                parseResult,
                json,
                cancellationToken,
                token => CommandHost.InvokeAsync(
                    plan,
                    (services, ct) =>
                    {
                        var handler = services.GetRequiredService<WorkersHandler>();
                        return handler.ExecuteControlAsync(workerName, action, ct);
                    },
                    token,
                    validate: false,
                    enableTelemetry: false));
        });
        return subcommand;
    }
}
