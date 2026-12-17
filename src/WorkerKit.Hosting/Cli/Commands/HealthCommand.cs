using WorkerKit.Hosting.Cli.Handlers;

namespace WorkerKit.Hosting.Cli.Commands;

internal static class HealthCommand
{
    public static Command Create(WorkerHostPlan plan, Option<bool> json)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(json);
        var command = new Command(
            "health",
            "Read health.json from the instance directory and print the status. Exit 0 when Healthy or Degraded, 1 when Unhealthy, 2 when the file is missing, 3 when it is stale, and 4 when it cannot be read.");
        command.SetAction((parseResult, cancellationToken) => CommandPipeline.RunAsync(
            parseResult,
            json,
            cancellationToken,
            token => CommandHost.InvokeAsync(
                plan.Args,
                (services, _) =>
                {
                    var handler = services.GetRequiredService<HealthHandler>();
                    return Task.FromResult(handler.Execute());
                },
                token,
                validate: false,
                enableTelemetry: false,
                identity: plan.Identity,
                configureHost: plan.HasConfiguration ? plan.Apply : null,
                operatingSystemIntegration: plan.OperatingSystemIntegration)));
        return command;
    }
}
