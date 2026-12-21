using Microsoft.Extensions.Configuration;

namespace WorkerKit.Sql;

/// <summary>
/// Registers provider-neutral SQL services.
/// <c>Data:Provider</c> is read when <see cref="IWorkerKitSqlDialect"/> is first resolved, not while this method runs.
/// A test that calls <c>UseSetting</c> after <c>ConfigureHost</c> therefore still selects the provider.
/// Provider packages call this method and then register their dialect.
/// </summary>
public static class WorkerKitSqlServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IWorkerKitSqlDialect"/>, <see cref="IWorkerKitBulkStageWriter"/>, <see cref="IDbConnectionFactory"/>,
    /// <see cref="IWorkerKitBulkCopy"/>, <see cref="ISchemaVersionStore"/>, and <see cref="SchemaMigrationRunner"/>.
    /// Existing registrations are left in place.
    /// </summary>
    /// <param name="services">Service collection to update.</param>
    /// <returns>The same <paramref name="services"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is null.</exception>
    /// <remarks>
    /// The dialect factory reads <see cref="IOptionsMonitor{TOptions}"/> for <see cref="DataOptions"/> on first resolution.
    /// When exactly one dialect is registered and <c>Data:Provider</c> is unset, empty, or <c>None</c>, that dialect is selected.
    /// When several dialects are registered, <c>Data:Provider</c> selects one.
    /// Set <c>Data:ConnectionString</c> before opening a connection.
    /// </remarks>
    public static IServiceCollection AddWorkerKitSql(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddOptions<DataOptions>().Configure<IConfiguration>(static (options, configuration) =>
        {
            var section = configuration.GetSection(DataOptions.SectionName);
            if (section[nameof(DataOptions.Provider)] is { } provider)
            {
                options.Provider = provider;
            }

            if (section[nameof(DataOptions.ConnectionString)] is { } connectionString)
            {
                options.ConnectionString = connectionString;
            }
        });
        services.TryAddSingleton<WorkerKitSqlDialectSelector>();
        services.TryAddSingleton<IWorkerKitSqlDialect>(static serviceProvider =>
            serviceProvider.GetRequiredService<WorkerKitSqlDialectSelector>().Dialect);
        services.TryAddSingleton<IWorkerKitBulkStageWriter>(static serviceProvider =>
            serviceProvider.GetRequiredService<WorkerKitSqlDialectSelector>().StageWriter);
        services.TryAddSingleton<IDbConnectionFactory, WorkerKitConnectionFactory>();
        services.TryAddSingleton<IWorkerKitBulkCopy, WorkerKitBulkCopy>();
        services.TryAddSingleton<ISchemaVersionStore, SchemaVersionStore>();
        services.TryAddSingleton<SchemaMigrationRunner>();
        return services;
    }
}
