using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using WorkerKit.Abstractions.Data;
using WorkerKit.Abstractions.Instances;
using WorkerKit.Abstractions.Options;
using WorkerKit.Abstractions.Queues;
using WorkerKit.Hosting.DependencyInjection;
using WorkerKit.Hosting.Health;
using WorkerKit.Hosting.Workers;
using WorkerKit.Sql.PostgreSql;
using WorkerKit.Sql.Queues;
using WorkerKit.Sql.Sqlite;
using WorkerKit.Testing;

namespace WorkerKit.Sql.Tests;

public sealed class SqlQueueHostTests
{
    [Fact]
    public async Task Queue_worker_drains_a_sqlite_queue()
    {
        var path = Path.Combine(Path.GetTempPath(), "wk-sql-queue-worker-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var handled = new List<string>();
            await using var tester = WorkerAppTester.Create<ProbeQueueWorker>()
                .ConfigureApp(app => app.ConfigureHost(builder =>
                {
                    builder.Services.AddWorkerKitSqlite();
                    builder.Services.AddSqlWorkQueue<string>(
                        SqlQueueTestJsonContext.Default.String,
                        options =>
                        {
                            options.SqliteDatabasePath = path;
                            options.QueueName = "probe";
                        });
                    builder.Services.AddQueueWorker<ProbeQueueWorker, string, ProbeHandler>(builder.Configuration, "probe");
                    builder.Services.AddSingleton(handled);
                }))
                .UseSetting("Queue:probe:Enabled", "true")
                .UseSetting("Data:Provider", "None")
                .Build();

            var writer = tester.Services.GetRequiredService<IWorkQueueWriter<string>>();
            await writer.EnqueueAsync("hello");
            await tester.RunBatchAsync<ProbeQueueWorker>();
            Assert.Equal(["hello"], handled);
        }
        finally
        {
            DeleteSqliteDatabase(path);
        }
    }

    [Fact]
    public async Task Dedicated_sqlite_path_keeps_data_store_health_check_healthy_when_provider_is_none()
    {
        var path = Path.Combine(Path.GetTempPath(), "wk-sql-queue-health-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Data:Provider"] = "None",
            }).Build());
            services.AddSingleton<IInstanceContext>(new StubInstance(Path.GetDirectoryName(path)!, Path.GetDirectoryName(path)!));
            services.AddOptions<DataOptions>().Configure(options => options.Provider = "None");
            services.AddWorkerKitSqlite();
            services.AddSqlWorkQueue<string>(
                SqlQueueTestJsonContext.Default.String,
                options => options.SqliteDatabasePath = Path.GetFileName(path));
            await using var provider = services.BuildServiceProvider();
            var queue = provider.GetRequiredService<SqlWorkQueue<string>>();
            await queue.EnsureSchemaAsync();
            var check = new DataStoreHealthCheck(
                provider.GetRequiredService<IOptionsMonitor<DataOptions>>(),
                provider.GetServices<IDbConnectionFactory>());
            var result = await check.CheckHealthAsync(new HealthCheckContext());
            Assert.Equal(HealthStatus.Healthy, result.Status);
            Assert.Single(provider.GetServices<IDbConnectionFactory>());
        }
        finally
        {
            DeleteSqliteDatabase(path);
        }
    }

    [Fact]
    public async Task Hybrid_provider_override_uses_sqlite_while_data_provider_stays_postgresql()
    {
        var path = Path.Combine(Path.GetTempPath(), "wk-sql-queue-hybrid-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Data:Provider"] = "PostgreSQL",
                ["Data:ConnectionString"] = "Host=localhost;Database=unused",
            }).Build());
            services.AddOptions<DataOptions>().Configure(options =>
            {
                options.Provider = "PostgreSQL";
                options.ConnectionString = "Host=localhost;Database=unused";
            });
            services.AddWorkerKitPostgreSql();
            services.AddWorkerKitSqlite();
            services.AddSqlWorkQueue<string>(
                SqlQueueTestJsonContext.Default.String,
                options =>
                {
                    options.Provider = WorkerKitSqlProvider.Sqlite;
                    options.SqliteDatabasePath = path;
                });
            await using var provider = services.BuildServiceProvider();
            var queue = provider.GetRequiredService<SqlWorkQueue<string>>();
            var id = await queue.EnqueueAsync("hybrid");
            var claimed = Assert.Single(await queue.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None));
            Assert.Equal(id, claimed.Id);
            Assert.Equal("hybrid", claimed.Payload);
        }
        finally
        {
            DeleteSqliteDatabase(path);
        }
    }

    // Microsoft.Data.Sqlite keeps pooled connections after Dispose, which locks the file on Windows.
    private static void DeleteSqliteDatabase(string path)
    {
        SqliteConnection.ClearAllPools();
        File.Delete(path);
        File.Delete(path + "-wal");
        File.Delete(path + "-shm");
    }

    private sealed class ProbeQueueWorker(
        WorkerContext context,
        IWorkQueue<string> queue,
        IOptionsMonitor<QueueWorkerOptions> options) : QueueWorker<string>(context, queue, options)
    {
        protected override string WorkerName => "probe";
    }

    private sealed class ProbeHandler(List<string> handled) : IWorkItemHandler<string>
    {
        public Task HandleAsync(WorkItem<string> item, CancellationToken cancellationToken)
        {
            handled.Add(item.Payload);
            return Task.CompletedTask;
        }
    }

    private sealed class StubInstance(string instanceDirectory, string dataDirectory) : IInstanceContext
    {
        public string InstanceName => "edge";
        public string InstallDirectory => instanceDirectory;
        public string InstanceDirectory => instanceDirectory;
        public string LogDirectory => Path.Combine(instanceDirectory, "logs");
        public string DataDirectory => dataDirectory;
        public string TempDirectory => Path.Combine(instanceDirectory, "temp");
        public string ResolvePath(string path) => Path.GetFullPath(Path.Combine(instanceDirectory, path));
    }
}
