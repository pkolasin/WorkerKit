using Microsoft.Extensions.DependencyInjection;

namespace WorkerKit.Hosting.AspNetCore;

internal sealed class WorkerWebHostState
{
    public string[] Args { get; set; } = [];

    public bool ConsoleRoutingApplied { get; set; }

    public WorkerCommands? Commands { get; set; }

    public List<Action<WorkerCommands>> DeferredCommandConfigurators { get; } = [];

    public List<IWebWorkerModule> WebModules { get; } = [];

    public static WorkerWebHostState? Find(IServiceCollection services)
    {
        for (var index = services.Count - 1; index >= 0; index--)
        {
            if (services[index].ServiceType == typeof(WorkerWebHostState)
                && services[index].ImplementationInstance is WorkerWebHostState state)
            {
                return state;
            }
        }

        return null;
    }

    public static WorkerWebHostState GetOrCreate(IServiceCollection services)
    {
        if (Find(services) is { } existing)
        {
            return existing;
        }

        var state = new WorkerWebHostState();
        services.AddSingleton(state);
        return state;
    }
}
