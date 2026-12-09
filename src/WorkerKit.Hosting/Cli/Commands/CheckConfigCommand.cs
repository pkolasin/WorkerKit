using WorkerKit.Hosting.Cli.Handlers;

namespace WorkerKit.Hosting.Cli.Commands;

internal static class CheckConfigCommand
{
    public static Command Create(WorkerHostPlan plan, Option<bool> json)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(json);
        var command = new Command("check-config", "Validate options and print a redacted configuration summary.");
        command.TreatUnmatchedTokensAsErrors = false;
        // --telemetry and --json are accepted because they are recursive. Telemetry is ignored.
        // --json selects the JSON envelope. The command does not record telemetry.
        command.SetAction((parseResult, cancellationToken) => CommandPipeline.RunAsync(
            parseResult,
            json,
            cancellationToken,
            token => CommandHost.InvokeAsync(
                plan.Args,
                (services, _) =>
                {
                    var handler = services.GetRequiredService<CheckConfigHandler>();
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
