using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WorkerKit.Abstractions.Workers;

namespace WorkerKit.Hosting.DependencyInjection;

/// <summary>Registers <see cref="IWorkerStateObserver"/> implementations with the dependency injection container.</summary>
public static class WorkerStateObserverServiceCollectionExtensions
{
    /// <summary>
    /// Adds <typeparamref name="TObserver"/> as an <see cref="IWorkerStateObserver"/> singleton.
    /// Multiple observers may be registered; each receives lifecycle events asynchronously.
    /// </summary>
    /// <typeparam name="TObserver">Observer implementation type.</typeparam>
    /// <param name="services">Service collection to update.</param>
    /// <returns>The same <paramref name="services"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is null.</exception>
    public static IServiceCollection AddWorkerStateObserver<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TObserver>(
        this IServiceCollection services)
        where TObserver : class, IWorkerStateObserver
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWorkerStateObserver, TObserver>());
        return services;
    }

    /// <summary>
    /// Adds <typeparamref name="TObserver"/> as an <see cref="IWorkerStateObserver"/> singleton.
    /// </summary>
    /// <typeparam name="TObserver">Observer implementation type.</typeparam>
    /// <param name="builder">Host builder whose services are updated.</param>
    /// <returns>The same <paramref name="builder"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> is null.</exception>
    public static IHostApplicationBuilder AddWorkerStateObserver<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TObserver>(
        this IHostApplicationBuilder builder)
        where TObserver : class, IWorkerStateObserver
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddWorkerStateObserver<TObserver>();
        return builder;
    }
}
