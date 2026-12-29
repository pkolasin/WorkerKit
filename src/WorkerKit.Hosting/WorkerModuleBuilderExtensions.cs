using Microsoft.Extensions.DependencyInjection.Extensions;

namespace WorkerKit.Hosting;

/// <summary>Registers modules on a <see cref="WorkerAppBuilder"/> or an <see cref="IHostApplicationBuilder"/>.</summary>
public static class WorkerModuleBuilderExtensions
{
    /// <summary>Adds <paramref name="descriptor"/> to the module catalog.</summary>
    /// <param name="app">Application builder whose commands build the hosts that see the catalog.</param>
    /// <param name="descriptor">Module to register.</param>
    /// <returns><paramref name="app"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="app"/> or <paramref name="descriptor"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="app"/> has already been run.</exception>
    /// <remarks>A module whose name is already registered, ignoring case, is skipped.</remarks>
    public static WorkerAppBuilder RegisterModule(this WorkerAppBuilder app, WorkerModuleDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(descriptor);
        app.EnsureNotStarted();
        app.Commands.Modules.TryAdd(descriptor);
        return app;
    }

    /// <summary>Adds a module named <paramref name="name"/> to the module catalog.</summary>
    /// <param name="app">Application builder whose commands build the hosts that see the catalog.</param>
    /// <param name="name">Module name.</param>
    /// <param name="description">Short description, or <see langword="null"/>.</param>
    /// <returns><paramref name="app"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="app"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty or white space.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="app"/> has already been run.</exception>
    /// <remarks>A module whose name is already registered, ignoring case, is skipped.</remarks>
    public static WorkerAppBuilder RegisterModule(this WorkerAppBuilder app, string name, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.RegisterModule(new WorkerModuleDescriptor(name, description));
    }

    /// <summary>Adds <paramref name="descriptor"/> to the module catalog of <paramref name="builder"/>.</summary>
    /// <param name="builder">Host application builder. It can be called before or after WorkerKit is added to the builder.</param>
    /// <param name="descriptor">Module to register.</param>
    /// <returns><paramref name="builder"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> or <paramref name="descriptor"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// A module whose name is already registered, ignoring case, is skipped.
    /// When WorkerKit is added later, modules registered before it are kept.
    /// </remarks>
    public static IHostApplicationBuilder RegisterWorkerModule(this IHostApplicationBuilder builder, WorkerModuleDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(descriptor);
        var catalog = WorkerModuleCatalog.Find(builder.Services);
        if (catalog is null)
        {
            catalog = new WorkerModuleCatalog();
            builder.Services.AddSingleton(catalog);
            builder.Services.TryAddSingleton<IWorkerModuleCatalog>(catalog);
        }

        catalog.TryAdd(descriptor);
        return builder;
    }

    /// <summary>
    /// Adds <paramref name="descriptor"/> to the module catalog of <paramref name="builder"/> if no module with the same
    /// name (ignoring case) is already registered.
    /// </summary>
    /// <param name="builder">Host application builder. It can be called before or after WorkerKit is added to the builder.</param>
    /// <param name="descriptor">Module to register.</param>
    /// <returns><see langword="true"/> when the module was added; <see langword="false"/> when a module with the same name is already registered.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> or <paramref name="descriptor"/> is <see langword="null"/>.</exception>
    public static bool TryRegisterWorkerModule(this IHostApplicationBuilder builder, WorkerModuleDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(descriptor);
        var catalog = WorkerModuleCatalog.Find(builder.Services);
        if (catalog is null)
        {
            catalog = new WorkerModuleCatalog();
            builder.Services.AddSingleton(catalog);
            builder.Services.TryAddSingleton<IWorkerModuleCatalog>(catalog);
        }

        return catalog.TryAdd(descriptor);
    }

    /// <summary>Returns whether a module with <paramref name="name"/> is registered in the module catalog of <paramref name="builder"/>.</summary>
    /// <param name="builder">Host application builder. It can be called before or after WorkerKit is added to the builder.</param>
    /// <param name="name">Module name. Comparison ignores case.</param>
    /// <returns><see langword="true"/> when the module is registered.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty or white space.</exception>
    /// <remarks>Uses the same catalog and name comparison as <see cref="TryRegisterWorkerModule"/>.</remarks>
    public static bool IsWorkerModuleRegistered(this IHostApplicationBuilder builder, string name)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return WorkerModuleCatalog.Find(builder.Services)?.Contains(name) ?? false;
    }

    /// <summary>Adds a module named <paramref name="name"/> to the module catalog of <paramref name="builder"/>.</summary>
    /// <param name="builder">Host application builder. It can be called before or after WorkerKit is added to the builder.</param>
    /// <param name="name">Module name.</param>
    /// <param name="description">Short description, or <see langword="null"/>.</param>
    /// <returns><paramref name="builder"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty or white space.</exception>
    /// <remarks>A module whose name is already registered, ignoring case, is skipped.</remarks>
    public static IHostApplicationBuilder RegisterWorkerModule(
        this IHostApplicationBuilder builder,
        string name,
        string? description = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.RegisterWorkerModule(new WorkerModuleDescriptor(name, description));
    }

    /// <summary>Creates <typeparamref name="TModule"/> and adds it with <see cref="AddModule(WorkerAppBuilder, IWorkerModule)"/>.</summary>
    /// <typeparam name="TModule">Module type with a public parameterless constructor.</typeparam>
    /// <param name="app">Application builder passed to <see cref="IWorkerModule.Configure"/>.</param>
    /// <returns><paramref name="app"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="app"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="app"/> has already been run.</exception>
    public static WorkerAppBuilder AddModule<TModule>(this WorkerAppBuilder app)
        where TModule : class, IWorkerModule, new()
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.AddModule(new TModule());
    }

    /// <summary>
    /// Registers <paramref name="module"/> in the module catalog and calls <see cref="IWorkerModule.Configure"/>.
    /// </summary>
    /// <param name="app">Application builder passed to <see cref="IWorkerModule.Configure"/>.</param>
    /// <param name="module">Module to add.</param>
    /// <returns><paramref name="app"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="app"/> or <paramref name="module"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The module name is empty or white space.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="app"/> has already been run.</exception>
    /// <remarks>
    /// When a module with the same name, ignoring case, is already registered, this call does nothing
    /// and does not call <see cref="IWorkerModule.Configure"/>.
    /// </remarks>
    public static WorkerAppBuilder AddModule(this WorkerAppBuilder app, IWorkerModule module)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(module);
        app.EnsureNotStarted();
        var descriptor = new WorkerModuleDescriptor(
            module.Name,
            module.Description,
            module.Version,
            module.CommandGroups,
            module.HealthCheckPrefixes,
            module.WorkerTypes);
        if (app.Commands.Modules.TryAdd(descriptor))
        {
            module.Configure(app);
        }

        return app;
    }
}
