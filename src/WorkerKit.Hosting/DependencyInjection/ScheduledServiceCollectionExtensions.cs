using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WorkerKit.Hosting.Configuration;
using WorkerKit.Hosting.Validation;
using WorkerKit.Hosting.Workers;

namespace WorkerKit.Hosting.DependencyInjection;

/// <summary>Registers cron-scheduled workers and their named options.</summary>
public static class ScheduledServiceCollectionExtensions
{
    /// <summary>
    /// Registers named <see cref="ScheduledWorkerOptions"/> from <c>Scheduled:{workerName}</c>
    /// and the hosted <typeparamref name="TWorker"/>.
    /// </summary>
    /// <typeparam name="TWorker">Hosted <see cref="ScheduledWorker"/> implementation.</typeparam>
    /// <param name="services">Service collection to update.</param>
    /// <param name="configuration">Configuration that contains <c>Scheduled:{workerName}</c>.</param>
    /// <param name="workerName">Name of the worker and of its options instance.</param>
    /// <returns>The same <paramref name="services"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/>, <paramref name="configuration"/>, or <paramref name="workerName"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="workerName"/> is empty or whitespace.</exception>
    public static IServiceCollection AddScheduledWorker<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TWorker>(
        this IServiceCollection services,
        IConfiguration configuration,
        string workerName)
        where TWorker : ScheduledWorker
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(workerName);

        var sectionPath = $"{ScheduledWorkerOptions.SectionName}:{workerName}";
        services.RememberSection(sectionPath);
        services.AddOptions<ScheduledWorkerOptions>(workerName)
            .BindNamed(configuration.GetSection(sectionPath), OptionsBinding.Bind)
            .ValidateOnStart();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidateOptions<ScheduledWorkerOptions>, ScheduledWorkerOptionsValidator>());
        services.AddHostedService<TWorker>();
        return services;
    }

    /// <summary>
    /// Registers named <see cref="ScheduledWorkerOptions"/> from <c>Scheduled:{workerName}</c>
    /// and the hosted <typeparamref name="TWorker"/>.
    /// </summary>
    /// <typeparam name="TWorker">Hosted <see cref="ScheduledWorker"/> implementation.</typeparam>
    /// <param name="builder">Host builder whose services and configuration are updated.</param>
    /// <param name="workerName">Name of the worker and of its options instance.</param>
    /// <returns>The same <paramref name="builder"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> or <paramref name="workerName"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="workerName"/> is empty or whitespace.</exception>
    public static IHostApplicationBuilder AddScheduledWorker<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TWorker>(
        this IHostApplicationBuilder builder,
        string workerName)
        where TWorker : ScheduledWorker
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddScheduledWorker<TWorker>(builder.Configuration, workerName);
        return builder;
    }
}
