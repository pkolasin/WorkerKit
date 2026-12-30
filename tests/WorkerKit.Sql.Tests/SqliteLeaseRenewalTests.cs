using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using WorkerKit.Abstractions.Options;
using WorkerKit.Abstractions.Queues;
using WorkerKit.Abstractions.Workers;
using WorkerKit.Hosting.Health;
using WorkerKit.Hosting.Pipeline;
using WorkerKit.Hosting.Workers;
using WorkerKit.Sql.PostgreSql;
using WorkerKit.Sql.Queues;
using WorkerKit.Sql.Sqlite;
using WorkerKit.Sql.SqlServer;

namespace WorkerKit.Sql.Tests;

public sealed class SqliteLeaseRenewalTests
{
    [Fact]
    public void BuildRenewLeaseBatchSql_generates_provider_specific_bulk_SQL_with_ownership_predicates()
    {
        var sqlite = new SqliteDialect();
        var sqliteSql = SqlWorkQueue<string>.BuildRenewLeaseBatchSql(sqlite, sqlite.QuoteIdentifier("worker_queue"), 2);
        Assert.Contains(@"RETURNING ""id""", sqliteSql, StringComparison.Ordinal);
        Assert.Contains(@"""leased_by"" = @Lease0", sqliteSql, StringComparison.Ordinal);
        Assert.Contains(@"""lease_until"" IS NOT NULL", sqliteSql, StringComparison.Ordinal);
        Assert.Contains(@"""lease_until"" >= @Now", sqliteSql, StringComparison.Ordinal);
        Assert.Contains(@"(""id"" = @Id0 AND ""attempt"" = @Att0 AND ""leased_by"" = @Lease0) OR (""id"" = @Id1 AND ""attempt"" = @Att1 AND ""leased_by"" = @Lease1)", sqliteSql, StringComparison.Ordinal);

        var pg = new PostgreSqlDialect();
        var pgSql = SqlWorkQueue<string>.BuildRenewLeaseBatchSql(pg, pg.QuoteIdentifier("worker_queue"), 2);
        Assert.Contains(@"RETURNING ""id""", pgSql, StringComparison.Ordinal);
        Assert.Contains(@"(""id"" = @Id0 AND ""attempt"" = @Att0 AND ""leased_by"" = @Lease0) OR (""id"" = @Id1 AND ""attempt"" = @Att1 AND ""leased_by"" = @Lease1)", pgSql, StringComparison.Ordinal);

        var ss = new SqlServerDialect();
        var ssSql = SqlWorkQueue<string>.BuildRenewLeaseBatchSql(ss, ss.QuoteIdentifier("worker_queue"), 2);
        Assert.Contains("OUTPUT INSERTED.[id]", ssSql, StringComparison.Ordinal);
        Assert.DoesNotContain("RETURNING", ssSql, StringComparison.Ordinal);
        Assert.Contains("([id] = @Id0 AND [attempt] = @Att0 AND [leased_by] = @Lease0) OR ([id] = @Id1 AND [attempt] = @Att1 AND [leased_by] = @Lease1)", ssSql, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sqlite_RenewLeaseBatchAsync_renews_held_items_omits_lost_and_handles_multi_chunk_batches()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"wk-sql-renew-{Guid.NewGuid():N}.db");
        try
        {
            var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 8, 0, 0, TimeSpan.Zero));
            var serializer = new JsonWorkItemSerializer<string>(SqlQueueTestJsonContext.Default.String);
            var options = new SqlQueueOptions
            {
                QueueName = "renew-batch",
                ConnectionString = $"Data Source={dbPath}",
                WorkerId = "worker-a",
            };
            var queueA = new SqlWorkQueue<string>(new SqliteDialect(), serializer, options, time: time);
            Assert.True(queueA.SupportsLeaseRenewal);

            // Enqueue 220 items (> 200 chunk size) to exercise multi-chunk bulk renewal
            var payloads = Enumerable.Range(0, 220).Select(i => ($"msg-{i}", (WorkItemEnqueueOptions?)null)).ToArray();
            await queueA.EnqueueBatchAsync(payloads);

            var claimed = await queueA.ClaimAsync(220, TimeSpan.FromSeconds(30), CancellationToken.None);
            Assert.Equal(220, claimed.Count);

            // Complete 1 item and tamper 1 item's attempt so only 218 are still held with matching attempt
            await queueA.CompleteAsync(claimed[0], CancellationToken.None);
            var wrongAttempt = claimed[1] with { Attempt = claimed[1].Attempt + 1 };
            var requestItems = new List<WorkItem<string>>(220) { claimed[0], wrongAttempt };
            requestItems.AddRange(claimed.Skip(2));

            time.Advance(TimeSpan.FromSeconds(10));
            var renewed = await queueA.RenewLeaseBatchAsync(requestItems, TimeSpan.FromSeconds(30), CancellationToken.None);
            Assert.Equal(218, renewed.Count);
            Assert.False(renewed.ContainsKey(claimed[0].Id));
            Assert.False(renewed.ContainsKey(claimed[1].Id));
            Assert.True(renewed.ContainsKey(claimed[2].Id));
            Assert.True(renewed.ContainsKey(claimed[219].Id));

            // Advance past original 30s lease (to 35s); renewed items are valid until 40s
            time.Advance(TimeSpan.FromSeconds(25));
            var renewedAfterOriginal = await queueA.RenewLeaseBatchAsync([claimed[2]], TimeSpan.FromSeconds(30), CancellationToken.None);
            Assert.Single(renewedAfterOriginal);

            // A copy that does not carry the lease id cannot renew, even from the same worker id.
            var withoutLeaseId = await queueA.RenewLeaseBatchAsync([claimed[2] with { LeaseId = null }], TimeSpan.FromSeconds(30), CancellationToken.None);
            Assert.Empty(withoutLeaseId);

            // A different lease id cannot renew worker-a's leases.
            var queueB = new SqlWorkQueue<string>(
                new SqliteDialect(),
                serializer,
                new SqlQueueOptions
                {
                    QueueName = "renew-batch",
                    ConnectionString = $"Data Source={dbPath}",
                    WorkerId = "worker-b",
                },
                time: time);
            var stolenAttempt = await queueB.RenewLeaseBatchAsync([claimed[2] with { LeaseId = "worker-b#" + Guid.NewGuid().ToString("n") }], TimeSpan.FromSeconds(30), CancellationToken.None);
            Assert.Empty(stolenAttempt);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TryDeleteFile(dbPath);
        }
    }

    [Fact]
    public async Task Sqlite_WorkQueueBatch_RenewLeaseAsync_and_workers_with_AutoRenewLease_succeed_past_initial_lease()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"wk-sql-wkr-renew-{Guid.NewGuid():N}.db");
        try
        {
            var time = new SignalingTimeProvider(new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 8, 0, 0, TimeSpan.Zero)));
            var serializer = new JsonWorkItemSerializer<string>(SqlQueueTestJsonContext.Default.String);
            var queue = new SqlWorkQueue<string>(
                new SqliteDialect(),
                serializer,
                new SqlQueueOptions
                {
                    QueueName = "sql-auto-renew",
                    ConnectionString = $"Data Source={dbPath}",
                    WorkerId = "worker-1",
                    DeleteOnComplete = false,
                },
                time: time);

            // 1. WorkQueueBatch.RenewLeaseAsync over SQLite
            await queue.EnqueueAsync("manual-1");
            var manualBatch = await WorkQueueBatch.ClaimAsync(queue, 1, TimeSpan.FromSeconds(30));
            var initialUntil = manualBatch.Items[0].LeaseUntil;
            time.Advance(TimeSpan.FromSeconds(10));
            var manualRenewed = await manualBatch.RenewLeaseAsync(TimeSpan.FromSeconds(30));
            Assert.Single(manualRenewed);
            Assert.True(manualBatch.Items[0].LeaseUntil > initialUntil);
            await manualBatch.AcknowledgeAsync(1);

            // 2. QueueWorker<T> with AutoRenewLease over SQLite
            await queue.EnqueueAsync("qw-1");
            var qwEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var qwRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var services = new ServiceCollection();
            services.AddScoped<IWorkItemHandler<string>>(_ => new DelegateHandler(async (_, ct) =>
            {
                qwEntered.TrySetResult();
                await qwRelease.Task.WaitAsync(ct);
            }));
            await using var provider = services.BuildServiceProvider();
            var hb = new WorkerHeartbeatRegistry(new StaticOptionsMonitor<HealthOptions>(new HealthOptions()), time);
            var context = new WorkerContext(
                provider.GetRequiredService<IServiceScopeFactory>(),
                hb,
                new NoOpWorkerIterationObserver(),
                NullLoggerFactory.Instance,
                telemetry: null,
                time: time);
            var workerOptions = new QueueWorkerOptions
            {
                BatchSize = 5,
                LeaseDuration = TimeSpan.FromSeconds(30),
                MaxRenewalDuration = TimeSpan.FromMinutes(5),
                AutoRenewLease = true,
            };

            using var qWorker = new SqlTestQueueWorker(context, queue, new StaticOptionsMonitor<QueueWorkerOptions>(workerOptions));
            var qwTask = qWorker.RunBatchAsync();
            await qwEntered.Task;

            // Advance 40s in 10s steps (past initial 30s lease), waiting deterministically for each renewal timer
            for (var i = 1; i <= 4; i++)
            {
                await time.AdvanceAfterNextTimerAsync(i, TimeSpan.FromSeconds(10));
            }

            await time.WaitForTimerCountAsync(5).WaitAsync(TimeSpan.FromSeconds(5));
            qwRelease.TrySetResult();
            var qwResult = await qwTask.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(WorkerIterationStatus.Succeeded, qwResult.Status);

            // 3. BatchQueueWorker<T> with AutoRenewLease over SQLite
            await queue.EnqueueAsync("bw-1");
            await queue.EnqueueAsync("bw-2");
            var bwEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var bwRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var bWorker = new SqlTestBatchWorker(
                context,
                queue,
                new StaticOptionsMonitor<QueueWorkerOptions>(workerOptions),
                async (batch, ct) =>
                {
                    bwEntered.TrySetResult();
                    await batch.AcknowledgeAsync(1, ct);
                    await bwRelease.Task.WaitAsync(ct);
                });

            var baseTimers = time.TimerCount;
            var bwTask = bWorker.RunBatchAsync();
            await bwEntered.Task;
            for (var i = 1; i <= 4; i++)
            {
                await time.AdvanceAfterNextTimerAsync(baseTimers + i, TimeSpan.FromSeconds(10));
            }

            await time.WaitForTimerCountAsync(baseTimers + 5).WaitAsync(TimeSpan.FromSeconds(5));
            bwRelease.TrySetResult();
            var bwResult = await bwTask.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(WorkerIterationStatus.Succeeded, bwResult.Status);
            Assert.Equal(2, bwResult.ItemCount);

            var stats = await queue.GetStatsAsync();
            Assert.Equal(0, stats.Pending);
            Assert.Equal(0, stats.Processing);
            Assert.Equal(4, stats.Completed);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TryDeleteFile(dbPath);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
    }

    private sealed class SignalingTimeProvider(FakeTimeProvider inner) : TimeProvider
    {
        private readonly object _gate = new();
        private int _timerCount;
        private TaskCompletionSource? _waiter;
        private int _targetCount;

        public override DateTimeOffset GetUtcNow() => inner.GetUtcNow();
        public override long GetTimestamp() => inner.GetTimestamp();
        public override long TimestampFrequency => inner.TimestampFrequency;
        public override TimeZoneInfo LocalTimeZone => inner.LocalTimeZone;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = inner.CreateTimer(callback, state, dueTime, period);
            lock (_gate)
            {
                _timerCount++;
                if (_waiter is not null && _timerCount >= _targetCount)
                {
                    var w = _waiter;
                    _waiter = null;
                    w.TrySetResult();
                }
            }

            return timer;
        }

        public int TimerCount
        {
            get
            {
                lock (_gate)
                {
                    return _timerCount;
                }
            }
        }

        public Task WaitForTimerCountAsync(int targetCount)
        {
            lock (_gate)
            {
                if (_timerCount >= targetCount)
                {
                    return Task.CompletedTask;
                }

                _targetCount = targetCount;
                _waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                return _waiter.Task;
            }
        }

        public async Task AdvanceAfterNextTimerAsync(int expectedTimerCount, TimeSpan delta)
        {
            await WaitForTimerCountAsync(expectedTimerCount).WaitAsync(TimeSpan.FromSeconds(5));
            inner.Advance(delta);
        }

        public void Advance(TimeSpan delta) => inner.Advance(delta);
    }

    private sealed class DelegateHandler(Func<WorkItem<string>, CancellationToken, Task> handle) : IWorkItemHandler<string>
    {
        public Task HandleAsync(WorkItem<string> item, CancellationToken cancellationToken) => handle(item, cancellationToken);
    }

    private sealed class SqlTestQueueWorker(
        WorkerContext context,
        IWorkQueue<string> queue,
        IOptionsMonitor<QueueWorkerOptions> options) : QueueWorker<string>(context, queue, options)
    {
        protected override string WorkerName => "sql-qw";
    }

    private sealed class SqlTestBatchWorker(
        WorkerContext context,
        IWorkQueue<string> queue,
        IOptionsMonitor<QueueWorkerOptions> options,
        Func<QueueBatchContext<string>, CancellationToken, Task> process) : BatchQueueWorker<string>(context, queue, options)
    {
        protected override string WorkerName => "sql-bw";
        protected override Task ProcessBatchAsync(QueueBatchContext<string> batch, CancellationToken cancellationToken) =>
            process(batch, cancellationToken);
    }

    private sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
