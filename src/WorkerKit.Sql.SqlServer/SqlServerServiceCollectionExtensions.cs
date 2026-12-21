namespace WorkerKit.Sql.SqlServer;

/// <summary>Registers the SQL Server dialect and <c>SqlBulkCopy</c> stage writer.</summary>
public static class SqlServerServiceCollectionExtensions
{
    /// <summary>
    /// Calls <see cref="WorkerKitSqlServiceCollectionExtensions.AddWorkerKitSql"/> and registers <see cref="SqlServerDialect"/> and <see cref="SqlServerBulkStageWriter"/>.
    /// </summary>
    /// <param name="services">Service collection to update.</param>
    /// <returns>The same <paramref name="services"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is null.</exception>
    public static IServiceCollection AddWorkerKitSqlServer(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddWorkerKitSql();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<WorkerKitSqlDialectRegistration, SqlServerDialectRegistration>());
        return services;
    }
}

/// <summary>SQL Server dialect registration.</summary>
internal sealed class SqlServerDialectRegistration : WorkerKitSqlDialectRegistration
{
    /// <summary>Creates the SQL Server registration.</summary>
    public SqlServerDialectRegistration()
        : base(new SqlServerDialect(), new SqlServerBulkStageWriter())
    {
    }
}
