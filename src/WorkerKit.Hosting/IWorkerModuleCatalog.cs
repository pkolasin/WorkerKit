namespace WorkerKit.Hosting;

/// <summary>
/// Modules registered with the host. The host always registers this service, even when no module is registered.
/// </summary>
public interface IWorkerModuleCatalog
{
    /// <summary>Registered modules in registration order. Empty when no module is registered.</summary>
    IReadOnlyList<WorkerModuleDescriptor> Modules { get; }

    /// <summary>Returns whether a module with <paramref name="name"/> is registered. Comparison ignores case.</summary>
    /// <param name="name">Module name.</param>
    /// <returns><see langword="true"/> when the module is registered.</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty or white space.</exception>
    bool Contains(string name);
}
