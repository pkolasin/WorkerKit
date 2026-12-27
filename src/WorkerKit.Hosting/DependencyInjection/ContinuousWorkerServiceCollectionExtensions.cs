using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WorkerKit.Hosting.Configuration;
using WorkerKit.Hosting.Validation;
using WorkerKit.Hosting.Workers;

namespace WorkerKit.Hosting.DependencyInjection;

/// <summary>Registers continuous supervised workers and their named options.</summary>
public static class ContinuousWorkerServiceCollectionExtensions
{
    /// <summary>
    /// Registers named <see cref="ContinuousWorkerOptions"/> from <c>Workers:Continuous:{workerName}</c>
    /// using AOT-safe manual binding and adds <typeparamref name="TWorker"/> as a hosted service.
    /// </summary>
    /// <typeparam name="TWorker">Hosted <see cref="ContinuousWorker"/> implementation.</typeparam>
    /// <param name="services">Service collection to update.</param>
    /// <param name="configuration">Configuration containing <c>Workers:Continuous:{workerName}</c>.</param>
    /// <param name="workerName">Unique name of the worker and its options instance.</param>
    /// <returns>The same <paramref name="services"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/>, <paramref name="configuration"/>, or <paramref name="workerName"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="workerName"/> is empty or whitespace.</exception>
    public static IServiceCollection AddContinuousWorker<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TWorker>(
        this IServiceCollection services,
        IConfiguration configuration,
        string workerName)
        where TWorker : ContinuousWorker
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(workerName);

        var sectionPath = $"{ContinuousWorkerOptions.SectionName}:{workerName}";
        services.RememberSection(sectionPath);
        services.AddOptions<ContinuousWorkerOptions>(workerName)
            .BindNamed(configuration.GetSection(sectionPath), ContinuousWorkerOptionsBinding.Bind)
            .ValidateOnStart();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidateOptions<ContinuousWorkerOptions>, ContinuousWorkerOptionsValidator>());
        RegisteredContinuousWorkerNames.GetOrAdd(services).Add(workerName);
        services.AddHostedService<TWorker>();
        return services;
    }

    /// <summary>
    /// Registers named <see cref="ContinuousWorkerOptions"/> from <c>Workers:Continuous:{workerName}</c>
    /// and adds <typeparamref name="TWorker"/> as a hosted service.
    /// </summary>
    /// <typeparam name="TWorker">Hosted <see cref="ContinuousWorker"/> implementation.</typeparam>
    /// <param name="builder">Host builder whose services and configuration are updated.</param>
    /// <param name="workerName">Unique name of the worker and its options instance.</param>
    /// <returns>The same <paramref name="builder"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> or <paramref name="workerName"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="workerName"/> is empty or whitespace.</exception>
    public static IHostApplicationBuilder AddContinuousWorker<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TWorker>(
        this IHostApplicationBuilder builder,
        string workerName)
        where TWorker : ContinuousWorker
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddContinuousWorker<TWorker>(builder.Configuration, workerName);
        return builder;
    }
}
