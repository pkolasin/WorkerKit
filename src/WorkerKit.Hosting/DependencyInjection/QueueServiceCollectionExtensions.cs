using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WorkerKit.Hosting.Configuration;
using WorkerKit.Hosting.Queues;
using WorkerKit.Hosting.Validation;

using WorkerKit.Abstractions.Options;
using WorkerKit.Abstractions.Queues;
using WorkerKit.Hosting.Workers;
namespace WorkerKit.Hosting.DependencyInjection;

/// <summary>Registers queue workers and the in-memory example queue.</summary>
public static class QueueServiceCollectionExtensions
{
    /// <summary>
    /// Registers named <see cref="QueueWorkerOptions"/> from <c>Queue:{workerName}</c>,
    /// a scoped <typeparamref name="THandler"/>, and the hosted <typeparamref name="TWorker"/>.
    /// Register <see cref="IWorkQueue{T}"/> first. <see cref="AddInMemoryQueueWorker{TWorker,TPayload,THandler}"/>
    /// does that with the example queue.
    /// </summary>
    /// <typeparam name="TWorker">Hosted <see cref="QueueWorker{T}"/> implementation.</typeparam>
    /// <typeparam name="TPayload">Payload carried by the queue.</typeparam>
    /// <typeparam name="THandler">Scoped handler for a claimed item.</typeparam>
    /// <param name="services">Service collection to update.</param>
    /// <param name="configuration">Configuration that contains <c>Queue:{workerName}</c>.</param>
    /// <param name="workerName">Name of the worker and of its options instance.</param>
    /// <returns>The same <paramref name="services"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/>, <paramref name="configuration"/>, or <paramref name="workerName"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="workerName"/> is empty or whitespace.</exception>
    public static IServiceCollection AddQueueWorker<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TWorker,
        TPayload,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] THandler>(
        this IServiceCollection services,
        IConfiguration configuration,
        string workerName)
        where TWorker : QueueWorker<TPayload>
        where THandler : class, IWorkItemHandler<TPayload>
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(workerName);

        var sectionPath = $"{QueueWorkerOptions.SectionName}:{workerName}";
        services.RememberSection(sectionPath);
        services.AddOptions<QueueWorkerOptions>(workerName)
            .BindNamed(configuration.GetSection(sectionPath), OptionsBinding.Bind)
            .ValidateOnStart();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidateOptions<QueueWorkerOptions>, QueueWorkerOptionsValidator>());
        services.AddScoped<IWorkItemHandler<TPayload>, THandler>();
        services.AddHostedService<TWorker>();
        return services;
    }

    /// <summary>
    /// Registers <see cref="InMemoryWorkQueue{T}"/> as <see cref="IWorkQueue{TPayload}"/>, <see cref="IWorkQueueWriter{TPayload}"/>, and <see cref="IQueuePendingSource"/>,
    /// then calls <see cref="AddQueueWorker{TWorker,TPayload,THandler}"/>.
    /// The in-memory queue is an example and is not durable.
    /// </summary>
    /// <typeparam name="TWorker">Hosted <see cref="QueueWorker{T}"/> implementation.</typeparam>
    /// <typeparam name="TPayload">Payload carried by the queue.</typeparam>
    /// <typeparam name="THandler">Scoped handler for a claimed item.</typeparam>
    /// <param name="services">Service collection to update.</param>
    /// <param name="configuration">Configuration that contains <c>Queue:{workerName}</c>.</param>
    /// <param name="workerName">Queue name passed to <see cref="InMemoryWorkQueue{T}"/> and to <see cref="AddQueueWorker{TWorker,TPayload,THandler}"/>.</param>
    /// <returns>The same <paramref name="services"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/>, <paramref name="configuration"/>, or <paramref name="workerName"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="workerName"/> is empty or whitespace.</exception>
    /// <remarks>The queue is constructed with the <see cref="TimeProvider"/> registered on <paramref name="services"/>.</remarks>
    public static IServiceCollection AddInMemoryQueueWorker<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TWorker,
        TPayload,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] THandler>(
        this IServiceCollection services,
        IConfiguration configuration,
        string workerName)
        where TWorker : QueueWorker<TPayload>
        where THandler : class, IWorkItemHandler<TPayload>
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(workerName);

        services.AddSingleton(sp => new InMemoryWorkQueue<TPayload>(sp.GetRequiredService<TimeProvider>(), workerName));
        services.AddSingleton<IWorkQueue<TPayload>>(sp => sp.GetRequiredService<InMemoryWorkQueue<TPayload>>());
        services.AddSingleton<IWorkQueueWriter<TPayload>>(sp => sp.GetRequiredService<InMemoryWorkQueue<TPayload>>());
        services.AddSingleton<IQueuePendingSource>(sp => sp.GetRequiredService<InMemoryWorkQueue<TPayload>>());
        return services.AddQueueWorker<TWorker, TPayload, THandler>(configuration, workerName);
    }

    /// <summary>
    /// Registers named <see cref="QueueWorkerOptions"/> from <c>Queue:{workerName}</c> and adds
    /// the hosted <typeparamref name="TWorker"/> (<see cref="BatchQueueWorker{T}"/>) without requiring an <see cref="IWorkItemHandler{T}"/>.
    /// Register <see cref="IWorkQueue{T}"/> or <see cref="WorkerKit.Hosting.Pipeline.IBatchMessageQueue{T}"/> first.
    /// </summary>
    /// <typeparam name="TWorker">Hosted <see cref="BatchQueueWorker{T}"/> implementation.</typeparam>
    /// <typeparam name="TPayload">Payload carried by the queue.</typeparam>
    /// <param name="services">Service collection to update.</param>
    /// <param name="configuration">Configuration that contains <c>Queue:{workerName}</c>.</param>
    /// <param name="workerName">Name of the worker and of its options instance.</param>
    /// <returns>The same <paramref name="services"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/>, <paramref name="configuration"/>, or <paramref name="workerName"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="workerName"/> is empty or whitespace.</exception>
    public static IServiceCollection AddBatchQueueWorker<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TWorker,
        TPayload>(
        this IServiceCollection services,
        IConfiguration configuration,
        string workerName)
        where TWorker : BatchQueueWorker<TPayload>
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(workerName);

        var sectionPath = $"{QueueWorkerOptions.SectionName}:{workerName}";
        services.RememberSection(sectionPath);
        services.AddOptions<QueueWorkerOptions>(workerName)
            .BindNamed(configuration.GetSection(sectionPath), OptionsBinding.Bind)
            .ValidateOnStart();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidateOptions<QueueWorkerOptions>, QueueWorkerOptionsValidator>());
        services.AddHostedService<TWorker>();
        return services;
    }

    /// <summary>
    /// Registers <see cref="InMemoryWorkQueue{T}"/> as <see cref="IWorkQueue{TPayload}"/>, <see cref="IWorkQueueWriter{TPayload}"/>, and <see cref="IQueuePendingSource"/>,
    /// then calls <see cref="AddBatchQueueWorker{TWorker,TPayload}"/>.
    /// The in-memory queue is an example and is not durable.
    /// </summary>
    /// <typeparam name="TWorker">Hosted <see cref="BatchQueueWorker{T}"/> implementation.</typeparam>
    /// <typeparam name="TPayload">Payload carried by the queue.</typeparam>
    /// <param name="services">Service collection to update.</param>
    /// <param name="configuration">Configuration that contains <c>Queue:{workerName}</c>.</param>
    /// <param name="workerName">Queue name passed to <see cref="InMemoryWorkQueue{T}"/> and to <see cref="AddBatchQueueWorker{TWorker,TPayload}"/>.</param>
    /// <returns>The same <paramref name="services"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/>, <paramref name="configuration"/>, or <paramref name="workerName"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="workerName"/> is empty or whitespace.</exception>
    public static IServiceCollection AddInMemoryBatchQueueWorker<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TWorker,
        TPayload>(
        this IServiceCollection services,
        IConfiguration configuration,
        string workerName)
        where TWorker : BatchQueueWorker<TPayload>
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(workerName);

        services.AddSingleton(sp => new InMemoryWorkQueue<TPayload>(sp.GetRequiredService<TimeProvider>(), workerName));
        services.AddSingleton<IWorkQueue<TPayload>>(sp => sp.GetRequiredService<InMemoryWorkQueue<TPayload>>());
        services.AddSingleton<IWorkQueueWriter<TPayload>>(sp => sp.GetRequiredService<InMemoryWorkQueue<TPayload>>());
        services.AddSingleton<IQueuePendingSource>(sp => sp.GetRequiredService<InMemoryWorkQueue<TPayload>>());
        return services.AddBatchQueueWorker<TWorker, TPayload>(configuration, workerName);
    }
}
