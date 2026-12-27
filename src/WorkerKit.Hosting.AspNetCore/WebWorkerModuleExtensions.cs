using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace WorkerKit.Hosting.AspNetCore;

/// <summary>
/// Registers and maps <see cref="IWebWorkerModule"/> implementations on a WorkerKit ASP.NET Core host.
/// </summary>
public static class WebWorkerModuleExtensions
{
    /// <summary>
    /// Creates <typeparamref name="TModule"/> and adds it with <see cref="AddWebModule(WebApplicationBuilder, IWebWorkerModule)"/>.
    /// </summary>
    /// <typeparam name="TModule">Module type with a public parameterless constructor.</typeparam>
    /// <param name="builder">The ASP.NET Core application builder.</param>
    /// <returns><paramref name="builder"/> for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException"><see cref="WorkerWebHostBuilderExtensions.AddWorkerKitWebHost"/> has not been called on <paramref name="builder"/>.</exception>
    public static WebApplicationBuilder AddWebModule<TModule>(this WebApplicationBuilder builder)
        where TModule : class, IWebWorkerModule, new()
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddWebModule(new TModule());
    }

    /// <summary>
    /// Registers <paramref name="module"/> in <see cref="IWorkerModuleCatalog"/> and invokes
    /// <see cref="IWebWorkerModule.Configure"/>.
    /// </summary>
    /// <param name="builder">The ASP.NET Core application builder.</param>
    /// <param name="module">Module to register.</param>
    /// <returns><paramref name="builder"/> for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> or <paramref name="module"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><see cref="IWebWorkerModule.Name"/> is empty or white space.</exception>
    /// <exception cref="InvalidOperationException"><see cref="WorkerWebHostBuilderExtensions.AddWorkerKitWebHost"/> has not been called on <paramref name="builder"/>.</exception>
    /// <remarks>
    /// Registration is idempotent by <see cref="IWebWorkerModule.Name"/> (ignoring case) against the shared
    /// <see cref="IWorkerModuleCatalog"/>. If a module with the same name is already registered, this method
    /// skips <see cref="IWebWorkerModule.Configure"/> and does not register <paramref name="module"/> for
    /// <see cref="MapWebModules"/>.
    /// </remarks>
    public static WebApplicationBuilder AddWebModule(this WebApplicationBuilder builder, IWebWorkerModule module)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(module);

        var commands = builder.GetWorkerCommands();
        var state = WorkerWebHostState.GetOrCreate(builder.Services);
        var descriptor = new WorkerModuleDescriptor(
            module.Name,
            module.Description,
            module.Version,
            module.CommandGroups,
            module.HealthCheckPrefixes,
            module.WorkerTypes);
        if (!((IHostApplicationBuilder)builder).TryRegisterWorkerModule(descriptor))
        {
            return builder;
        }

        state.WebModules.Add(module);
        module.Configure(builder, commands);
        return builder;
    }

    /// <summary>
    /// Invokes <see cref="IWebWorkerModule.MapEndpoints"/> on every module added through
    /// <see cref="AddWebModule(WebApplicationBuilder, IWebWorkerModule)"/> in registration order.
    /// </summary>
    /// <param name="app">The built <see cref="WebApplication"/>.</param>
    /// <returns><paramref name="app"/> for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="app"/> is <see langword="null"/>.</exception>
    public static WebApplication MapWebModules(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var state = app.Services.GetService<WorkerWebHostState>();
        if (state is null)
        {
            return app;
        }

        foreach (var module in state.WebModules)
        {
            module.MapEndpoints(app);
        }

        return app;
    }
}
