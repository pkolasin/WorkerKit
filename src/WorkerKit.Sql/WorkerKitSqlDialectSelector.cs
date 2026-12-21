namespace WorkerKit.Sql;

/// <summary>Selects the dialect registration for the current <c>Data:Provider</c>.</summary>
internal sealed class WorkerKitSqlDialectSelector
{
    public WorkerKitSqlDialectSelector(
        IEnumerable<WorkerKitSqlDialectRegistration> registrations,
        IOptionsMonitor<DataOptions> options)
    {
        ArgumentNullException.ThrowIfNull(registrations);
        ArgumentNullException.ThrowIfNull(options);
        var registered = registrations.ToArray();
        var provider = options.CurrentValue.Provider?.Trim() ?? "";
        var selected = Select(registered, provider);
        Dialect = selected.Dialect;
        StageWriter = selected.StageWriter;
    }

    public IWorkerKitSqlDialect Dialect { get; }

    public IWorkerKitBulkStageWriter StageWriter { get; }

    private static WorkerKitSqlDialectRegistration Select(
        WorkerKitSqlDialectRegistration[] registered,
        string provider)
    {
        if (registered.Length == 0)
        {
            throw new InvalidOperationException(
                "No WorkerKit SQL dialect is registered. Call AddWorkerKitSqlServer, AddWorkerKitPostgreSql, or AddWorkerKitSqlite. Data:Provider is read when the dialect is first resolved, not when AddWorkerKitSql is called.");
        }

        if (IsUnset(provider))
        {
            if (registered.Length == 1)
            {
                return registered[0];
            }

            throw new InvalidOperationException(
                "Data:Provider must be SqlServer, PostgreSQL, or Sqlite when more than one WorkerKit SQL dialect is registered. The value is read when the dialect is first resolved, not when AddWorkerKitSql is called.");
        }

        if (!WorkerKitSql.TryParseProvider(provider, out var parsed))
        {
            throw new InvalidOperationException(
                "Data:Provider must be SqlServer, PostgreSQL, or Sqlite when the WorkerKit SQL dialect is resolved. The value is read when the dialect is first resolved, not when AddWorkerKitSql is called.");
        }

        foreach (var registration in registered)
        {
            if (registration.Dialect.Provider == parsed)
            {
                return registration;
            }
        }

        throw new InvalidOperationException(
            $"Data:Provider is {provider}, but that WorkerKit SQL dialect is not registered. Call the matching AddWorkerKitSqlServer, AddWorkerKitPostgreSql, or AddWorkerKitSqlite method.");
    }

    private static bool IsUnset(string provider) =>
        provider.Length == 0
        || provider.Equals(DataOptions.NoneProvider, StringComparison.OrdinalIgnoreCase);
}
