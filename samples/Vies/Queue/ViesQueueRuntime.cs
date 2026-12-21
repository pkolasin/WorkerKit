using WorkerKit.Abstractions.Instances;
using WorkerKit.Abstractions.Options;
using WorkerKit.Abstractions.Queues;
using WorkerKit.Hosting.Queues;
using WorkerKit.Sql;
using WorkerKit.Sql.Queues;

namespace WorkerKit.Samples.Vies.Queue;

/// <summary>
/// Queue selected from <see cref="ViesQueueOptions.Storage"/> when the queue is first resolved.
/// Resolution is delayed so a test <c>UseSetting</c> applied after <c>ConfigureHost</c> still selects the store.
/// </summary>
internal sealed class ViesQueueRuntime
{
    public ViesQueueRuntime(IWorkQueue<ViesQueuePayload> queue, SqlWorkQueue<ViesQueuePayload>? sql)
    {
        Queue = queue;
        Sql = sql;
    }

    public IWorkQueue<ViesQueuePayload> Queue { get; }

    public IWorkQueueWriter<ViesQueuePayload> Writer => (IWorkQueueWriter<ViesQueuePayload>)Queue;

    public IQueuePendingSource Pending => (IQueuePendingSource)Queue;

    public SqlWorkQueue<ViesQueuePayload>? Sql { get; }

    public static ViesQueueRuntime Create(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = services.GetRequiredService<IOptionsMonitor<ViesQueueOptions>>().CurrentValue;
        var storage = string.IsNullOrWhiteSpace(options.Storage) ? ViesQueueOptions.InMemory : options.Storage.Trim();
        if (storage.Equals(ViesQueueOptions.Sqlite, StringComparison.OrdinalIgnoreCase)
            || storage.Equals(ViesQueueOptions.PostgreSql, StringComparison.OrdinalIgnoreCase)
            || storage.Equals(ViesQueueOptions.SqlServer, StringComparison.OrdinalIgnoreCase))
        {
            var sql = CreateSql(services, options, storage);
            return new ViesQueueRuntime(sql, sql);
        }

        var memory = new InMemoryWorkQueue<ViesQueuePayload>(
            services.GetRequiredService<TimeProvider>(),
            ViesQueueWorker.WorkerNameValue);
        return new ViesQueueRuntime(memory, sql: null);
    }

    private static SqlWorkQueue<ViesQueuePayload> CreateSql(
        IServiceProvider services,
        ViesQueueOptions options,
        string storage)
    {
        var sqlOptions = new SqlQueueOptions
        {
            QueueName = ViesQueueWorker.WorkerNameValue,
        };
        WorkerKitSqlProvider provider;
        if (storage.Equals(ViesQueueOptions.Sqlite, StringComparison.OrdinalIgnoreCase))
        {
            provider = WorkerKitSqlProvider.Sqlite;
            sqlOptions.SqliteDatabasePath = string.IsNullOrWhiteSpace(options.SqliteDatabasePath)
                ? "vies-queue.db"
                : options.SqliteDatabasePath.Trim();
        }
        else
        {
            provider = storage.Equals(ViesQueueOptions.PostgreSql, StringComparison.OrdinalIgnoreCase)
                ? WorkerKitSqlProvider.PostgreSql
                : WorkerKitSqlProvider.SqlServer;
            var configuration = services.GetRequiredService<IConfiguration>();
            sqlOptions.ConnectionString = ViesQueueOptionsValidator.ResolveConnectionString(options, configuration);
        }

        sqlOptions.Provider = provider;
        return new SqlWorkQueue<ViesQueuePayload>(
            CreateDialect(provider),
            new JsonWorkItemSerializer<ViesQueuePayload>(ViesJsonContext.Default.ViesQueuePayload),
            sqlOptions,
            services.GetService<IOptionsMonitor<DataOptions>>(),
            services.GetService<IInstanceContext>(),
            services.GetService<TimeProvider>());
    }

    private static IWorkerKitSqlDialect CreateDialect(WorkerKitSqlProvider provider) =>
        provider switch
        {
            WorkerKitSqlProvider.Sqlite => new WorkerKit.Sql.Sqlite.SqliteDialect(),
            WorkerKitSqlProvider.PostgreSql => new WorkerKit.Sql.PostgreSql.PostgreSqlDialect(),
            WorkerKitSqlProvider.SqlServer => new WorkerKit.Sql.SqlServer.SqlServerDialect(),
            _ => throw new InvalidOperationException("Unsupported VIES queue provider " + provider + "."),
        };
}
