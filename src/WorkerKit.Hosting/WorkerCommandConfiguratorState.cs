namespace WorkerKit.Hosting;

/// <summary>
/// Command callbacks queued by <c>ConfigureWorkerCommands</c> on an <see cref="IHostApplicationBuilder"/>,
/// and the <see cref="WorkerCommands"/> catalog attached to that builder, if any.
/// </summary>
internal sealed class WorkerCommandConfiguratorState
{
    public WorkerCommands? Commands { get; set; }

    /// <summary>True when the builder belongs to a host that a <see cref="WorkerAppBuilder"/> command builds after the command was selected.</summary>
    public bool CommandSelectedBeforeBuild { get; set; }

    public List<Action<WorkerCommands>> Pending { get; } = [];

    public static WorkerCommandConfiguratorState? Find(IServiceCollection services)
    {
        for (var index = services.Count - 1; index >= 0; index--)
        {
            if (services[index].ServiceType == typeof(WorkerCommandConfiguratorState)
                && services[index].ImplementationInstance is WorkerCommandConfiguratorState state)
            {
                return state;
            }
        }

        return null;
    }

    public static WorkerCommandConfiguratorState GetOrCreate(IServiceCollection services)
    {
        if (Find(services) is { } existing)
        {
            return existing;
        }

        var state = new WorkerCommandConfiguratorState();
        services.AddSingleton(state);
        return state;
    }

    /// <summary>Applies queued callbacks to <paramref name="commands"/> in registration order.</summary>
    public void Attach(WorkerCommands commands)
    {
        Commands = commands;
        if (Pending.Count == 0)
        {
            return;
        }

        var pending = Pending.ToArray();
        Pending.Clear();
        foreach (var configure in pending)
        {
            configure(commands);
        }
    }

    /// <summary>
    /// Marks the builder as built by a command that was already selected, and warns about callbacks that can no longer add commands.
    /// </summary>
    public static void MarkCommandSelectedBeforeBuild(IServiceCollection services)
    {
        var state = GetOrCreate(services);
        state.CommandSelectedBeforeBuild = true;
        if (state.Commands is not null || state.Pending.Count == 0)
        {
            return;
        }

        var count = state.Pending.Count;
        state.Pending.Clear();
        Warn(count);
    }

    public static void Warn(int count)
    {
        using var factory = LoggerFactory.Create(static logging => logging.AddConsole(console => console.LogToStandardErrorThreshold = LogLevel.Trace));
        factory.CreateLogger("WorkerKit.Hosting.Modules").LogWarning(
            "{Count} ConfigureWorkerCommands callback(s) were not applied: this host is built by a WorkerAppBuilder command after the command was selected, so commands can no longer be added. Register commands before the host is built with app.Commands or WorkerAppBuilder.Commands.",
            count);
    }
}
