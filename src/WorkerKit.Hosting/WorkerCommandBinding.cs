using System.Diagnostics.CodeAnalysis;
using WorkerKit.Abstractions.Commands;
using WorkerKit.Hosting.Cli;

namespace WorkerKit.Hosting;

/// <summary>
/// Attaches the host action to an <see cref="IWorkerCommand"/>. The command tree is built from
/// <c>TCommand.Spec</c> and does not construct the command. Execution resolves it from DI.
/// </summary>
internal static class WorkerCommandBinding
{
    public static Command Bind<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TCommand>(
        string[] args,
        Option<bool> telemetry,
        Option<bool> json,
        WorkerHostPlan plan,
        IReadOnlyList<string> groupPath,
        out WorkerCommandRegistration registration)
        where TCommand : class, IWorkerCommand
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(telemetry);
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(groupPath);
        var spec = TCommand.Spec ?? throw new InvalidOperationException("The command spec is missing.");
        var defined = CommandSpecTranslator.Translate(spec, out var symbols);
        var commandRegistration = new WorkerCommandRegistration(
            groupPath,
            spec,
            TCommand.ValidateOptions,
            TCommand.EnableTelemetry,
            isBuiltIn: false,
            (services, commandArgs, cancellationToken) =>
            {
                var command = services.GetRequiredService<TCommand>();
                return command.ExecuteAsync(commandArgs, cancellationToken);
            });
        registration = commandRegistration;
        plan.Add(static builder => builder.Services.AddScoped<TCommand>());
        defined.SetAction((parseResult, cancellationToken) =>
        {
            Func<CancellationToken, Task<int>> invoke = token => CommandHost.InvokeAsync(
                args,
                (services, commandToken) =>
                {
                    SensitiveValues.MarkParse(CommandOutputScope.Redactor, spec, parseResult, symbols);
                    return commandRegistration.Execute(
                        services,
                        new ParsedCommandArgs(parseResult, symbols),
                        commandToken);
                },
                token,
                TCommand.ValidateOptions,
                TCommand.EnableTelemetry || parseResult.GetValue(telemetry),
                plan.Identity,
                plan.HasConfiguration ? plan.Apply : null,
                plan.OperatingSystemIntegration);
            if (TCommand.OwnsStandardOutput)
            {
                return CommandPipeline.RunOwningStandardOutput(cancellationToken, invoke);
            }

            return CommandPipeline.RunAsync(parseResult, json, cancellationToken, invoke);
        });
        return defined;
    }
}
