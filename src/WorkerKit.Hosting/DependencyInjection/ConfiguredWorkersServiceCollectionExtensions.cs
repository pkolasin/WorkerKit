using Microsoft.Extensions.DependencyInjection.Extensions;
using WorkerKit.Hosting.Configuration;
using WorkerKit.Hosting.Validation;
using WorkerKit.Hosting.Workers;

namespace WorkerKit.Hosting.DependencyInjection;

/// <summary>Registers AOT-safe configuration-driven multi-instance continuous workers.</summary>
public static class ConfiguredWorkersServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="WorkerTypeRegistry"/>, binds <see cref="ConfiguredWorkersOptions"/> from <c>Workers:Instances</c>
    /// without reflection, validates instances on startup and in <c>check-config</c>, and adds <see cref="ConfiguredWorkerHost"/>.
    /// </summary>
    /// <param name="services">Service collection to update.</param>
    /// <param name="configuration">Application configuration.</param>
    /// <param name="configureTypes">Callback that registers worker type factories on <see cref="WorkerTypeRegistry"/>.</param>
    /// <returns>The same <paramref name="services"/> instance.</returns>
    public static IServiceCollection AddConfiguredWorkers(
        this IServiceCollection services,
        IConfiguration configuration,
        Action<WorkerTypeRegistry> configureTypes)
    {
        return services.AddConfiguredWorkers(configuration, configureTypes, ConfiguredWorkersOptions.SectionName);
    }

    /// <summary>
    /// Registers <see cref="WorkerTypeRegistry"/>, binds <see cref="ConfiguredWorkersOptions"/> from <paramref name="sectionName"/>
    /// without reflection, validates instances on startup and in <c>check-config</c>, and adds <see cref="ConfiguredWorkerHost"/>.
    /// </summary>
    /// <param name="services">Service collection to update.</param>
    /// <param name="configuration">Application configuration.</param>
    /// <param name="configureTypes">Callback that registers worker type factories on <see cref="WorkerTypeRegistry"/>.</param>
    /// <param name="sectionName">Configuration section containing named worker instances.</param>
    /// <returns>The same <paramref name="services"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/>, <paramref name="configuration"/>, or <paramref name="configureTypes"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="sectionName"/> is empty or whitespace.</exception>
    public static IServiceCollection AddConfiguredWorkers(
        this IServiceCollection services,
        IConfiguration configuration,
        Action<WorkerTypeRegistry> configureTypes,
        string sectionName)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(configureTypes);
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionName);

        var registry = GetOrAddRegistry(services);
        configureTypes(registry);

        services.RememberSection(sectionName);
        services.AddOptions<ConfiguredWorkersOptions>()
            .Configure(options => ConfiguredWorkersOptionsBinding.Bind(options, configuration.GetSection(sectionName), sectionName))
            .ValidateOnStart();

        if (!services.Any(static d => d.ServiceType == typeof(IValidateOptions<ConfiguredWorkersOptions>)))
        {
            services.AddSingleton<IValidateOptions<ConfiguredWorkersOptions>>(static sp =>
                new ConfiguredWorkersValidator(
                    sp.GetRequiredService<IConfiguration>(),
                    sp.GetRequiredService<WorkerTypeRegistry>(),
                    sp.GetService<RegisteredContinuousWorkerNames>()));
        }

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, ConfiguredWorkerHost>());
        return services;
    }

    /// <summary>
    /// Registers <see cref="WorkerTypeRegistry"/>, binds <see cref="ConfiguredWorkersOptions"/> from <c>Workers:Instances</c>,
    /// and adds <see cref="ConfiguredWorkerHost"/>.
    /// </summary>
    /// <param name="builder">Host builder whose services and configuration are updated.</param>
    /// <param name="configureTypes">Callback that registers worker type factories on <see cref="WorkerTypeRegistry"/>.</param>
    /// <returns>The same <paramref name="builder"/> instance.</returns>
    public static IHostApplicationBuilder AddConfiguredWorkers(
        this IHostApplicationBuilder builder,
        Action<WorkerTypeRegistry> configureTypes)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddConfiguredWorkers(builder.Configuration, configureTypes, ConfiguredWorkersOptions.SectionName);
        return builder;
    }

    /// <summary>
    /// Registers <see cref="WorkerTypeRegistry"/>, binds <see cref="ConfiguredWorkersOptions"/> from <paramref name="sectionName"/>,
    /// and adds <see cref="ConfiguredWorkerHost"/>.
    /// </summary>
    /// <param name="builder">Host builder whose services and configuration are updated.</param>
    /// <param name="configureTypes">Callback that registers worker type factories on <see cref="WorkerTypeRegistry"/>.</param>
    /// <param name="sectionName">Configuration section containing named worker instances.</param>
    /// <returns>The same <paramref name="builder"/> instance.</returns>
    public static IHostApplicationBuilder AddConfiguredWorkers(
        this IHostApplicationBuilder builder,
        Action<WorkerTypeRegistry> configureTypes,
        string sectionName)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddConfiguredWorkers(builder.Configuration, configureTypes, sectionName);
        return builder;
    }

    private static WorkerTypeRegistry GetOrAddRegistry(IServiceCollection services)
    {
        foreach (var descriptor in services)
        {
            if (descriptor.ServiceType == typeof(WorkerTypeRegistry)
                && descriptor.ImplementationInstance is WorkerTypeRegistry existing)
            {
                return existing;
            }
        }

        var created = new WorkerTypeRegistry();
        services.AddSingleton(created);
        return created;
    }
}
