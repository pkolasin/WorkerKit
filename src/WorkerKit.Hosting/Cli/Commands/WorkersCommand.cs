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
            "Read workers.json from the instance directory and print worker status. Exit 0 when Healthy or Degraded, 1 when Unhealthy, 2 when the file is missing, 3 when it is stale, and 4 when it cannot be read.");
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
        return command;
    }
}
