namespace WorkerKit.Sql.PostgreSql;

/// <summary>Registers the PostgreSQL dialect and binary <c>COPY</c> stage writer.</summary>
public static class PostgreSqlServiceCollectionExtensions
{
    /// <summary>
    /// Calls <see cref="WorkerKitSqlServiceCollectionExtensions.AddWorkerKitSql"/> and registers <see cref="PostgreSqlDialect"/> and <see cref="NpgsqlBulkStageWriter"/>.
    /// </summary>
    /// <param name="services">Service collection to update.</param>
    /// <param name="configure">Optional callback that sets <see cref="PostgreSqlOptions"/>.</param>
    /// <returns>The same <paramref name="services"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is null.</exception>
    public static IServiceCollection AddWorkerKitPostgreSql(
        this IServiceCollection services,
        Action<PostgreSqlOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddWorkerKitSql();
        services.AddOptions<PostgreSqlOptions>();
        if (configure is not null)
        {
            services.Configure(configure);
        }

        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<WorkerKitSqlDialectRegistration, PostgreSqlDialectRegistration>());
        return services;
    }
}

/// <summary>PostgreSQL dialect registration resolved from <see cref="PostgreSqlOptions"/>.</summary>
internal sealed class PostgreSqlDialectRegistration : WorkerKitSqlDialectRegistration
{
    /// <summary>Creates the PostgreSQL registration.</summary>
    /// <param name="options">PostgreSQL options.</param>
    public PostgreSqlDialectRegistration(IOptions<PostgreSqlOptions> options)
        : base(new PostgreSqlDialect(options.Value), new NpgsqlBulkStageWriter())
    {
    }
}
