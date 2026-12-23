namespace WorkerKit.Hosting;

/// <summary>
/// Module list shared by a <see cref="WorkerAppBuilder"/> and the hosts its commands build.
/// The same instance is registered in every host built from that application, so modules registered
/// on the application and modules registered on a host builder through <c>RegisterWorkerModule</c> end up in one list.
/// </summary>
internal sealed class WorkerModuleCatalog : IWorkerModuleCatalog
{
    private readonly List<WorkerModuleDescriptor> _modules = [];
    private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    public IReadOnlyList<WorkerModuleDescriptor> Modules
    {
        get
        {
            lock (_gate)
            {
                return _modules.ToArray();
            }
        }
    }

    public bool Contains(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        lock (_gate)
        {
            return _names.Contains(name);
        }
    }

    /// <summary>Adds <paramref name="descriptor"/> unless a module with the same name is already registered.</summary>
    /// <returns><see langword="true"/> when the descriptor was added.</returns>
    public bool TryAdd(WorkerModuleDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        lock (_gate)
        {
            if (!_names.Add(descriptor.Name))
            {
                return false;
            }

            _modules.Add(descriptor);
            return true;
        }
    }

    /// <summary>Finds the catalog stored on <paramref name="services"/>, if one was registered.</summary>
    public static WorkerModuleCatalog? Find(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        for (var index = services.Count - 1; index >= 0; index--)
        {
            var descriptor = services[index];
            if (descriptor.ServiceType == typeof(WorkerModuleCatalog)
                && descriptor.ImplementationInstance is WorkerModuleCatalog catalog)
            {
                return catalog;
            }
        }

        return null;
    }

    /// <summary>
    /// Registers <paramref name="catalog"/> on <paramref name="services"/> as the module catalog.
    /// A catalog registered earlier on the same services is replaced, and its modules are copied over.
    /// </summary>
    public static void Attach(IServiceCollection services, WorkerModuleCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(catalog);
        var existing = Find(services);
        if (ReferenceEquals(existing, catalog))
        {
            return;
        }

        if (existing is not null)
        {
            foreach (var module in existing.Modules)
            {
                catalog.TryAdd(module);
            }
        }

        for (var index = services.Count - 1; index >= 0; index--)
        {
            if (services[index].ServiceType == typeof(WorkerModuleCatalog)
                || services[index].ServiceType == typeof(IWorkerModuleCatalog))
            {
                services.RemoveAt(index);
            }
        }

        services.AddSingleton(catalog);
        services.AddSingleton<IWorkerModuleCatalog>(catalog);
    }
}
