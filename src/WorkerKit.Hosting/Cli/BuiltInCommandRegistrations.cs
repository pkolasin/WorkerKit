using WorkerKit.Hosting.Cli.Handlers;

namespace WorkerKit.Hosting.Cli;

/// <summary>
/// Catalog entries for the read-only diagnostics. <c>run</c> and <c>help</c> stay on the CLI tree only.
/// </summary>
internal static class BuiltInCommandRegistrations
{
    public static WorkerCommandRegistration Version(WorkerHostPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var spec = new CommandSpec("version", "Print the host version.").ForAgents(CommandRisk.ReadOnly);
        return new WorkerCommandRegistration(
            [],
            spec,
            validateOptions: false,
            enableTelemetry: false,
            isBuiltIn: true,
            (services, _, _) =>
            {
                var identity = services.GetService<WorkerKit.Abstractions.Identity.WorkerAppIdentity>() ?? plan.Identity ?? AppIdentity.Current;
                var output = CommandOutputScope.Current
                    ?? throw new InvalidOperationException("Command output is not scoped.");
                return Task.FromResult(new VersionHandler(output).Execute(identity));
            });
    }

    public static WorkerCommandRegistration CheckConfig(WorkerHostPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var spec = new CommandSpec("check-config", "Validate options and print a redacted configuration summary.")
            .ForAgents(CommandRisk.ReadOnly);
        return new WorkerCommandRegistration(
            [],
            spec,
            validateOptions: false,
            enableTelemetry: false,
            isBuiltIn: true,
            (services, _, _) =>
            {
                var handler = services.GetRequiredService<CheckConfigHandler>();
                return Task.FromResult(handler.Execute());
            });
    }
}
