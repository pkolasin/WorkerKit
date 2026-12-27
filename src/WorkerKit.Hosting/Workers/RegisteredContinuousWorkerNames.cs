namespace WorkerKit.Hosting.Workers;

internal sealed class RegisteredContinuousWorkerNames
{
    private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);

    public void Add(string name) => _names.Add(name);

    public bool Contains(string name) => _names.Contains(name);

    public static RegisteredContinuousWorkerNames GetOrAdd(IServiceCollection services)
    {
        foreach (var descriptor in services)
        {
            if (descriptor.ServiceType == typeof(RegisteredContinuousWorkerNames)
                && descriptor.ImplementationInstance is RegisteredContinuousWorkerNames existing)
            {
                return existing;
            }
        }

        var created = new RegisteredContinuousWorkerNames();
        services.AddSingleton(created);
        return created;
    }
}
