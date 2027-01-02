using Microsoft.Extensions.DependencyInjection.Extensions;
using WorkerKit.Hosting.Configuration;
using WorkerKit.Hosting.Pipeline;

namespace WorkerKit.Hosting.DependencyInjection;

/// <summary>
/// Registers two-phase ordered pipeline shutdown coordination (<see cref="IWorkerShutdownCoordinator"/>).
/// </summary>
public static class PipelineShutdownServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="WorkerShutdownOptions"/> and <see cref="WorkerShutdownCoordinator"/> as both
    /// <see cref="IWorkerShutdownCoordinator"/> and <see cref="IHostedService"/>.
    /// </summary>
    /// <param name="services">Service collection to update.</param>
    /// <param name="configuration">Host configuration supplying <c>Workers:Shutdown</c>.</param>
    /// <param name="configure">Optional callback to override <see cref="WorkerShutdownOptions"/>.</param>
    /// <returns>The same <paramref name="services"/> instance.</returns>
    public static IServiceCollection AddWorkerPipelineShutdown(
        this IServiceCollection services,
        IConfiguration configuration,
        Action<WorkerShutdownOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.RememberSection(WorkerShutdownOptions.SectionName);
        OptionsBinding.AddOptionsWithBinder<WorkerShutdownOptions>(services,
            configuration.GetSection(WorkerShutdownOptions.SectionName),
            WorkerShutdownOptionsBinding.Bind);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<WorkerShutdownOptions>, WorkerShutdownOptionsValidator>());

        if (configure is not null)
        {
            services.PostConfigure(configure);
        }

        services.TryAddSingleton<WorkerShutdownCoordinator>();
        services.TryAddSingleton<IWorkerShutdownCoordinator>(static sp => sp.GetRequiredService<WorkerShutdownCoordinator>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, WorkerShutdownCoordinator>(
            static sp => sp.GetRequiredService<WorkerShutdownCoordinator>()));

        return services;
    }
}
