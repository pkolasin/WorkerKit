using WorkerKit.Hosting.Cli.Handlers;

namespace WorkerKit.Hosting.Cli.Commands;

internal static class ModulesCommand
{
    public static Command Create(WorkerHostPlan plan, Option<bool> json)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(json);
        var command = new Command("modules", "List the modules registered with the host.");
        command.SetAction((parseResult, cancellationToken) => CommandPipeline.RunAsync(
            parseResult,
            json,
            cancellationToken,
            token => CommandHost.InvokeAsync(
                plan,
                (services, _) =>
                {
                    var handler = services.GetRequiredService<ModulesHandler>();
                    return Task.FromResult(handler.Execute());
                },
                token,
                validate: false,
                enableTelemetry: false)));
        return command;
    }
}
