using WorkerKit.Abstractions.Workers;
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

    public static WorkerCommandRegistration Health(WorkerHostPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var spec = new CommandSpec(
            "health",
            "Read health.json from the instance directory and print the status. Exit 0 when Healthy or Degraded, 1 when Unhealthy, 2 when the file is missing, 3 when it is stale, and 4 when it cannot be read.")
            .ForAgents(CommandRisk.ReadOnly);
        return new WorkerCommandRegistration(
            [],
            spec,
            validateOptions: false,
            enableTelemetry: false,
            isBuiltIn: true,
            (services, _, _) =>
            {
                var handler = services.GetRequiredService<Handlers.HealthHandler>();
                return Task.FromResult(handler.Execute());
            });
    }

    public static WorkerCommandRegistration Workers(WorkerHostPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var spec = new CommandSpec(
            "workers",
            "Read workers.json from the instance directory and print worker status. Exit 0 when Healthy or Degraded, 1 when Unhealthy, 2 when the file is missing, 3 when it is stale, and 4 when it cannot be read.")
            .ForAgents(CommandRisk.ReadOnly);
        return new WorkerCommandRegistration(
            [],
            spec,
            validateOptions: false,
            enableTelemetry: false,
            isBuiltIn: true,
            (services, _, cancellationToken) =>
            {
                var handler = services.GetRequiredService<Handlers.WorkersHandler>();
                return handler.ExecuteAsync(cancellationToken);
            });
    }

    public static WorkerCommandRegistration Modules(WorkerHostPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var spec = new CommandSpec("modules", "List the modules registered with the host.").ForAgents(CommandRisk.ReadOnly);
        return new WorkerCommandRegistration(
            [],
            spec,
            validateOptions: false,
            enableTelemetry: false,
            isBuiltIn: true,
            (services, _, _) =>
            {
                var handler = services.GetRequiredService<Handlers.ModulesHandler>();
                return Task.FromResult(handler.Execute());
            });
    }

    public static WorkerCommandRegistration WorkerControl(
        WorkerHostPlan plan,
        string subcommandName,
        string description,
        WorkerControlAction action)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var nameArg = new CommandArgument<string>("name", "Registered worker name.");
        var spec = new CommandSpec(subcommandName, description)
        {
            nameArg,
        }.ForAgents(CommandRisk.Destructive);
        return new WorkerCommandRegistration(
            ["workers"],
            spec,
            validateOptions: false,
            enableTelemetry: false,
            isBuiltIn: true,
            (services, args, cancellationToken) =>
            {
                var workerName = args.Get(nameArg) ?? string.Empty;
                var handler = services.GetRequiredService<Handlers.WorkersHandler>();
                return handler.ExecuteControlAsync(workerName, action, cancellationToken);
            });
    }
}
