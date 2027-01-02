using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using WorkerKit.Hosting.Configuration;
using WorkerKit.Hosting.Health;
using WorkerKit.Hosting.Ipc;
using WorkerKit.Hosting.Security;
using WorkerKit.Hosting.Telemetry;
using WorkerKit.Hosting.Validation;

using WorkerKit.Abstractions.Options;
using WorkerKit.Abstractions.Workers;
using WorkerKit.Hosting.Workers;
namespace WorkerKit.Hosting.DependencyInjection;

/// <summary>Registers the framework services that every worker host receives.</summary>
public static class InfrastructureServiceCollectionExtensions
{
    /// <summary>
    /// Registers framework options, health checks, and <see cref="WorkerContext"/>.
    /// Connector clients, workers, and stores are added from <c>ConfigureHost</c>.
    /// </summary>
    /// <param name="services">Service collection to update.</param>
    /// <param name="configuration">Configuration that supplies the framework option sections.</param>
    /// <returns>The same <paramref name="services"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="configuration"/> is null.</exception>
    /// <remarks>Registers <see cref="TimeProvider.System"/> as the <see cref="TimeProvider"/> singleton used by the host.</remarks>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        return services.AddWorkerKitInfrastructure(configuration, httpHealthListener: true);
    }

    /// <summary>
    /// Registers framework options, health checks, and <see cref="WorkerContext"/>.
    /// Connector clients, workers, and stores are added from <c>ConfigureHost</c>.
    /// </summary>
    /// <param name="services">Service collection to update.</param>
    /// <param name="configuration">Configuration that supplies the framework option sections.</param>
    /// <param name="httpHealthListener">
    /// When true, registers <see cref="HealthEndpointWorker"/>. When false, the <c>HttpListener</c> host is omitted
    /// so an ASP.NET Core application can map health on Kestrel. The default is true.
    /// </param>
    /// <returns>The same <paramref name="services"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="configuration"/> is null.</exception>
    /// <remarks>Registers <see cref="TimeProvider.System"/> as the <see cref="TimeProvider"/> singleton used by the host.</remarks>
    public static IServiceCollection AddWorkerKitInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration,
        bool httpHealthListener = true)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.RememberSection(HealthOptions.SectionName);
        OptionsBinding.AddOptionsWithBinder<HealthOptions>(services, configuration.GetSection(HealthOptions.SectionName), OptionsBinding.Bind);
        services.AddSingleton<IValidateOptions<HealthOptions>, HealthOptionsValidator>();
        services.RememberSection(DataOptions.SectionName);
        OptionsBinding.AddOptionsWithBinder<DataOptions>(services, configuration.GetSection(DataOptions.SectionName), OptionsBinding.Bind);
        services.AddSingleton<IValidateOptions<DataOptions>, DataOptionsValidator>();
        services.RememberSection(LogFileOptions.SectionName);
        OptionsBinding.AddOptionsWithBinder<LogFileOptions>(services, configuration.GetSection(LogFileOptions.SectionName), OptionsBinding.Bind);
        services.AddSingleton<IValidateOptions<LogFileOptions>, LogFileOptionsValidator>();
        services.RememberSection(InstanceOptions.SectionName);
        OptionsBinding.AddOptionsWithBinder<InstanceOptions>(services, configuration.GetSection(InstanceOptions.SectionName), OptionsBinding.Bind);
        services.AddSingleton<IValidateOptions<InstanceOptions>, InstanceOptionsValidator>();
        services.RememberSection(IpcOptions.SectionName);
        OptionsBinding.AddOptionsWithBinder<IpcOptions>(services, configuration.GetSection(IpcOptions.SectionName), IpcOptionsBinding.Bind);
        services.AddSingleton<IValidateOptions<IpcOptions>, IpcOptionsValidator>();

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IWorkerHeartbeat, WorkerHeartbeatRegistry>();
        services.AddSingleton<WorkerStatusRegistry>();
        services.AddSingleton<IWorkerStatusRegistry>(static sp => sp.GetRequiredService<WorkerStatusRegistry>());
        services.AddSingleton<IWorkerStatusReporter>(static sp => sp.GetRequiredService<WorkerStatusRegistry>());
        services.AddSingleton<WorkerController>();
        services.AddSingleton<IWorkerController>(static sp => sp.GetRequiredService<WorkerController>());
        // run and a connector command that enables telemetry replace this with the OpenTelemetry observer.
        services.AddSingleton<IWorkerIterationObserver, NoOpWorkerIterationObserver>();
        services.AddSingleton<WorkerContext>(static serviceProvider => new WorkerContext(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            serviceProvider.GetRequiredService<IWorkerHeartbeat>(),
            serviceProvider.GetRequiredService<IWorkerIterationObserver>(),
            serviceProvider.GetRequiredService<ILoggerFactory>(),
            serviceProvider.GetService<WorkerTelemetry>(),
            serviceProvider.GetRequiredService<TimeProvider>(),
            serviceProvider.GetRequiredService<IWorkerStatusReporter>()));
        if (httpHealthListener)
        {
            services.AddHostedService<HealthEndpointWorker>();
        }

        services.AddHealthChecks()
            .AddCheck("self", () => HealthCheckResult.Healthy("process is running"), tags: ["live"])
            .AddCheck<WorkerHeartbeatHealthCheck>("workers", tags: ["live", "ready"])
            .AddCheck<WorkerStatusHealthCheck>("worker-status", tags: ["live", "ready"])
            .AddCheck<InstanceDirectoriesHealthCheck>("instance-dirs", tags: ["ready"])
            .AddCheck<DataStoreHealthCheck>("data-store", tags: ["ready"]);
        services.AddSingleton<IValidateOptions<HealthCheckServiceOptions>, DuplicateHealthCheckNameValidator>();
        services.AddOptions<HealthCheckServiceOptions>().ValidateOnStart();
        services.AddSingleton<IRedactor>(static services => new ConfigurationRedactor(
            services.GetRequiredService<IConfiguration>(),
            services.GetRequiredService<OptionsSectionCatalog>()));
        services.AddSingleton<IHealthCheckPublisher, LoggingHealthCheckPublisher>();
        services.AddSingleton<IHealthCheckPublisher, FileHealthCheckPublisher>();
        services.AddSingleton<IHealthCheckPublisher, FileWorkerStatusPublisher>();
        services.AddSingleton<FileWorkerStatusReader>();
        services.AddSingleton<IpcClient>();
        services.TryAddSingleton<IWorkerStatusReader, IpcWorkerStatusReader>();
        services.AddHostedService<IpcServer>();
        services.AddOptions<HealthCheckPublisherOptions>()
            .Configure<IOptions<HealthOptions>>((publisher, health) =>
            {
                publisher.Delay = TimeSpan.FromSeconds(2);
                publisher.Period = TimeSpan.FromSeconds(Math.Max(1, health.Value.PublisherPeriodSeconds));
                publisher.Predicate = _ => true;
            });

        return services;
    }
}
