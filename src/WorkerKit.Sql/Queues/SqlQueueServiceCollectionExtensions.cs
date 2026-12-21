using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using WorkerKit.Abstractions.Instances;
using WorkerKit.Abstractions.Queues;

namespace WorkerKit.Sql.Queues;

/// <summary>Registers <see cref="SqlWorkQueue{T}"/> and its health check.</summary>
public static class SqlQueueServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="SqlWorkQueue{T}"/> as <see cref="IWorkQueue{T}"/>, <see cref="IWorkQueueWriter{T}"/>, and <see cref="IQueuePendingSource"/>.
    /// Call a provider registration such as <c>AddWorkerKitSqlite</c> first.
    /// A <see cref="SqlQueueOptions.Provider"/>, <see cref="SqlQueueOptions.ConnectionString"/>, or <see cref="SqlQueueOptions.SqliteDatabasePath"/> override opens connections directly and does not register a second <see cref="IDbConnectionFactory"/>.
    /// SQLite is single-node local disk only.
    /// </summary>
    /// <typeparam name="T">Payload type.</typeparam>
    /// <param name="services">Service collection to update.</param>
    /// <param name="typeInfo">AOT JSON type info for <typeparamref name="T"/>.</param>
    /// <param name="configure">Optional callback that sets <see cref="SqlQueueOptions"/>.</param>
    /// <returns>The same <paramref name="services"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="typeInfo"/> is null.</exception>
    public static IServiceCollection AddSqlWorkQueue<T>(
        this IServiceCollection services,
        JsonTypeInfo<T> typeInfo,
        Action<SqlQueueOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(typeInfo);
        var options = new SqlQueueOptions();
        configure?.Invoke(options);
        services.AddSingleton(options);
        services.AddSingleton<IWorkItemSerializer<T>>(new JsonWorkItemSerializer<T>(typeInfo));
        services.AddSingleton(sp => CreateQueue<T>(sp, options));
        services.AddSingleton<IWorkQueue<T>>(sp => sp.GetRequiredService<SqlWorkQueue<T>>());
        services.AddSingleton<IWorkQueueWriter<T>>(sp => sp.GetRequiredService<SqlWorkQueue<T>>());
        services.AddSingleton<IQueuePendingSource>(sp => sp.GetRequiredService<SqlWorkQueue<T>>());
        services.AddHealthChecks()
            .AddCheck<SqlQueueHealthCheck<T>>("sql-queue-" + options.QueueName, tags: ["ready"]);
        services.AddSingleton(sp => new SqlQueueHealthCheck<T>(sp.GetRequiredService<SqlWorkQueue<T>>()));
        return services;
    }

    private static SqlWorkQueue<T> CreateQueue<T>(IServiceProvider services, SqlQueueOptions options)
    {
        var dialect = ResolveDialect(services, options);
        var needsDataOptions = string.IsNullOrWhiteSpace(options.SqliteDatabasePath)
            && string.IsNullOrWhiteSpace(options.ConnectionString);
        return new SqlWorkQueue<T>(
            dialect,
            services.GetRequiredService<IWorkItemSerializer<T>>(),
            options,
            needsDataOptions ? services.GetService<IOptionsMonitor<DataOptions>>() : null,
            services.GetService<IInstanceContext>(),
            services.GetService<TimeProvider>());
    }

    private static IWorkerKitSqlDialect ResolveDialect(IServiceProvider services, SqlQueueOptions options)
    {
        var provider = options.Provider;
        if (provider is null && !string.IsNullOrWhiteSpace(options.SqliteDatabasePath))
        {
            provider = WorkerKitSqlProvider.Sqlite;
        }

        if (provider is { } selected)
        {
            foreach (var registration in services.GetServices<WorkerKitSqlDialectRegistration>())
            {
                if (registration.Dialect.Provider == selected)
                {
                    return registration.Dialect;
                }
            }

            throw new InvalidOperationException(
                "SqlQueueOptions.Provider is " + selected + ", but that WorkerKit SQL dialect is not registered.");
        }

        return services.GetRequiredService<IWorkerKitSqlDialect>();
    }
}
