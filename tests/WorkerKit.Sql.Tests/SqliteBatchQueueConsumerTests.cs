using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using WorkerKit.Abstractions.Instances;
using WorkerKit.Abstractions.Options;
using WorkerKit.Abstractions.Queues;
using WorkerKit.Hosting.DependencyInjection;
using WorkerKit.Hosting.Ipc;
using WorkerKit.Hosting.Pipeline;
using WorkerKit.Hosting.Workers;
using WorkerKit.Sql.Queues;
using WorkerKit.Sql.Sqlite;

namespace WorkerKit.Sql.Tests;

public sealed class SqliteBatchQueueConsumerTests
{
    [Fact]
    public async Task Competing_BatchQueueWorkers_over_Sqlite_SqlWorkQueue_process_all_items_without_duplicates()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"wk-sql-compete-{Guid.NewGuid():N}.db");
        var tempDir = Path.Combine(Path.GetTempPath(), $"wk-sql-inst-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var options = new SqlQueueOptions
            {
                QueueName = "compete-batch",
                ConnectionString = $"Data Source={dbPath}",
            };
            var queue1 = new SqlWorkQueue<string>(
                new SqliteDialect(),
                new JsonWorkItemSerializer<string>(SqlQueueTestJsonContext.Default.String),
                options);
            var queue2 = new SqlWorkQueue<string>(
                new SqliteDialect(),
                new JsonWorkItemSerializer<string>(SqlQueueTestJsonContext.Default.String),
                options);

            const int totalItems = 20;
            for (var i = 0; i < totalItems; i++)
            {
                await queue1.EnqueueAsync($"msg-{i}");
            }

            var processed = new ConcurrentBag<string>();
            var builder = Host.CreateApplicationBuilder();
            builder.Services.AddSingleton<IInstanceContext>(new TempInstanceContext(tempDir));
            builder.Services.AddSingleton(WorkerKit.Abstractions.Identity.WorkerAppIdentity.FromAssembly(typeof(SqliteBatchQueueConsumerTests).Assembly));
            builder.Services.AddWorkerKitInfrastructure(builder.Configuration, httpHealthListener: false);
            builder.Services.Configure<IpcOptions>(o => o.Enabled = false);
            builder.Services.AddOptions<QueueWorkerOptions>("sql-batch-1").Configure(o =>
            {
                o.Enabled = true;
                o.BatchSize = 4;
                o.MinIdleDelay = TimeSpan.FromMilliseconds(20);
                o.MaxIdleDelay = TimeSpan.FromMilliseconds(100);
            });
            builder.Services.AddOptions<QueueWorkerOptions>("sql-batch-2").Configure(o =>
            {
                o.Enabled = true;
                o.BatchSize = 4;
                o.MinIdleDelay = TimeSpan.FromMilliseconds(20);
                o.MaxIdleDelay = TimeSpan.FromMilliseconds(100);
            });
            builder.Services.AddHostedService(sp => new SqlBatchWorker(
                sp.GetRequiredService<WorkerContext>(),
                "sql-batch-1",
                queue1,
                sp.GetRequiredService<IOptionsMonitor<QueueWorkerOptions>>(),
                processed));
            builder.Services.AddHostedService(sp => new SqlBatchWorker(
                sp.GetRequiredService<WorkerContext>(),
                "sql-batch-2",
                queue2,
                sp.GetRequiredService<IOptionsMonitor<QueueWorkerOptions>>(),
                processed));

            using var host = builder.Build();
            await host.StartAsync();

            // The handler records items before the worker acknowledges the batch.
            // GetPendingCountAsync excludes items that are still leased, so also wait until no item is processing.
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (DateTime.UtcNow < deadline)
            {
                if (processed.Count >= totalItems)
                {
                    var stats = await queue1.GetStatsAsync(CancellationToken.None);
                    if (stats.Pending + stats.Delayed + stats.Processing == 0)
                    {
                        break;
                    }
                }

                await Task.Delay(25);
            }

            await host.StopAsync();

            Assert.Equal(totalItems, processed.Count);
            Assert.Equal(totalItems, processed.Distinct(StringComparer.Ordinal).Count());
            Assert.Equal(0, await queue1.GetPendingCountAsync(CancellationToken.None));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { File.Delete(dbPath); } catch { }
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task WorkQueueBatch_ClaimAsync_with_waitTimeout_works_over_Sqlite_SqlWorkQueue()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"wk-sql-wait-{Guid.NewGuid():N}.db");
        try
        {
            var queue = new SqlWorkQueue<string>(
                new SqliteDialect(),
                new JsonWorkItemSerializer<string>(SqlQueueTestJsonContext.Default.String),
                new SqlQueueOptions
                {
                    QueueName = "wait-sql",
                    ConnectionString = $"Data Source={dbPath}",
                });

            var empty = await WorkQueueBatch.ClaimAsync(
                queue,
                max: 5,
                leaseDuration: TimeSpan.FromSeconds(30),
                waitTimeout: TimeSpan.FromMilliseconds(50),
                pollInterval: TimeSpan.FromMilliseconds(15));
            Assert.Empty(empty.Items);

            var claimTask = WorkQueueBatch.ClaimAsync(
                queue,
                max: 5,
                leaseDuration: TimeSpan.FromSeconds(30),
                waitTimeout: TimeSpan.FromSeconds(5),
                pollInterval: TimeSpan.FromMilliseconds(20));

            await Task.Delay(40);
            await queue.EnqueueAsync("delayed-arrival");

            var claimed = await claimTask;
            Assert.Single(claimed.Items);
            Assert.Equal("delayed-arrival", claimed.Items[0].Payload);
            await claimed.AcknowledgeAsync(1);
            Assert.Equal(0, await queue.GetPendingCountAsync(CancellationToken.None));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { File.Delete(dbPath); } catch { }
        }
    }

    private sealed class SqlBatchWorker : BatchQueueWorker<string>
    {
        private readonly string _name;
        private readonly ConcurrentBag<string> _processed;

        public SqlBatchWorker(
            WorkerContext context,
            string name,
            IWorkQueue<string> queue,
            IOptionsMonitor<QueueWorkerOptions> options,
            ConcurrentBag<string> processed)
            : base(context, queue, options)
        {
            _name = name;
            _processed = processed;
        }

        protected override string WorkerName => _name;

        protected override Task ProcessBatchAsync(QueueBatchContext<string> batch, CancellationToken cancellationToken)
        {
            foreach (var item in batch.Items)
            {
                _processed.Add(item);
            }

            return Task.CompletedTask;
        }
    }

    private sealed class TempInstanceContext(string root) : IInstanceContext
    {
        public string InstanceName => "default";
        public string InstallDirectory => root;
        public string InstanceDirectory => root;
        public string DataDirectory => Path.Combine(root, "data");
        public string LogDirectory => Path.Combine(root, "logs");
        public string TempDirectory => Path.Combine(root, "temp");
        public string ResolvePath(string path) => Path.IsPathRooted(path) ? path : Path.Combine(root, path);
    }
}
