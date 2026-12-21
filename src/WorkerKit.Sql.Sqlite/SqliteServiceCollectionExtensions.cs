namespace WorkerKit.Sql.Sqlite;

/// <summary>Registers the SQLite dialect and prepared-insert stage writer.</summary>
public static class SqliteServiceCollectionExtensions
{
    /// <summary>
    /// Calls <see cref="WorkerKitSqlServiceCollectionExtensions.AddWorkerKitSql"/> and registers <see cref="SqliteDialect"/> and <see cref="SqliteBulkStageWriter"/>.
    /// SQLite is single-writer and is intended for a local disk on one node, not a shared network drive.
    /// </summary>
    /// <param name="services">Service collection to update.</param>
    /// <param name="configure">Optional callback that sets <see cref="SqliteOptions"/>.</param>
    /// <returns>The same <paramref name="services"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is null.</exception>
    public static IServiceCollection AddWorkerKitSqlite(
        this IServiceCollection services,
        Action<SqliteOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddWorkerKitSql();
        services.AddOptions<SqliteOptions>();
        if (configure is not null)
        {
            services.Configure(configure);
        }

        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<WorkerKitSqlDialectRegistration, SqliteDialectRegistration>());
        return services;
    }
}

/// <summary>SQLite dialect registration resolved from <see cref="SqliteOptions"/>.</summary>
internal sealed class SqliteDialectRegistration : WorkerKitSqlDialectRegistration
{
    /// <summary>Creates the SQLite registration.</summary>
    /// <param name="options">SQLite options.</param>
    public SqliteDialectRegistration(IOptions<SqliteOptions> options)
        : base(new SqliteDialect(options.Value), new SqliteBulkStageWriter())
    {
    }
}
