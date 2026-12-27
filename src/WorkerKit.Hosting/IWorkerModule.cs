namespace WorkerKit.Hosting;

/// <summary>
/// A module that registers its commands, host services, and catalog entry on a <see cref="WorkerAppBuilder"/>.
/// Add it with <see cref="WorkerModuleBuilderExtensions.AddModule{TModule}(WorkerAppBuilder)"/>
/// or <see cref="WorkerModuleBuilderExtensions.AddModule(WorkerAppBuilder, IWorkerModule)"/>.
/// </summary>
public interface IWorkerModule
{
    /// <summary>Module name. Must not be empty or white space. Names are compared ignoring case.</summary>
    string Name { get; }

    /// <summary>Short description of the module. The default is <see langword="null"/>.</summary>
    string? Description => null;

    /// <summary>Module version shown by the <c>modules</c> command. The default is <see langword="null"/>.</summary>
    string? Version => null;

    /// <summary>Root command groups the module adds, shown by the <c>modules</c> command. The default is <see langword="null"/>.</summary>
    IReadOnlyList<string>? CommandGroups => null;

    /// <summary>Health check name prefixes the module uses, shown by the <c>modules</c> command. The default is <see langword="null"/>.</summary>
    IReadOnlyList<string>? HealthCheckPrefixes => null;

    /// <summary>Configured worker type names the module registers with <c>AddConfiguredWorkers</c>, shown by the <c>modules</c> command. The default is <see langword="null"/>.</summary>
    IReadOnlyList<string>? WorkerTypes => null;

    /// <summary>Registers the module's commands and host callbacks.</summary>
    /// <param name="app">Application builder to configure.</param>
    void Configure(WorkerAppBuilder app);
}
