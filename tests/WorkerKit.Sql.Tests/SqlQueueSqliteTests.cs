using System.Diagnostics;
using Microsoft.Data.Sqlite;
using WorkerKit.Abstractions.Queues;
using WorkerKit.Sql.Queues;
using WorkerKit.Sql.Sqlite;

namespace WorkerKit.Sql.Tests;

public sealed class SqlQueueSqliteTests
{
    [Fact]
    public async Task Lifecycle_complete_retry_dead_letter_requeue_and_prune()
    {
        await using var harness = await Harness.CreateAsync();
        var queue = harness.Queue;
        var id = await queue.EnqueueAsync("one");
        var claimed = Assert.Single(await queue.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None));
        Assert.Equal(id, claimed.Id);
        await queue.ReleaseAsync(claimed, TimeSpan.Zero, CancellationToken.None);
        claimed = Assert.Single(await queue.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None));
        Assert.Equal(2, claimed.Attempt);
        await queue.FailAsync(claimed, "poison", CancellationToken.None);
        var dead = Assert.Single(await queue.GetDeadLettersAsync());
        Assert.Equal("poison", dead.Reason);
        Assert.True(await queue.RequeueDeadLetterAsync(dead.Id));
        claimed = Assert.Single(await queue.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None));
        await queue.CompleteAsync(claimed, CancellationToken.None);
        Assert.Empty(await queue.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None));

        harness.Options.DeleteOnComplete = false;
        var retained = await harness.CreateQueueAsync();
        var retainedId = await retained.EnqueueAsync("keep");
        var retainedItem = Assert.Single(await retained.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None));
        await retained.CompleteAsync(retainedItem, CancellationToken.None);
        var stats = await retained.GetStatsAsync();
        Assert.Equal(1, stats.Completed);
        var pruned = await retained.PruneAsync(TimeSpan.Zero, TimeSpan.Zero);
        Assert.Equal(1, pruned.CompletedDeleted);
        _ = retainedId;
    }

    [Fact]
    public async Task Expired_lease_is_reclaimed_and_the_stale_worker_cannot_complete()
    {
        await using var harness = await Harness.CreateAsync();
        var first = harness.Queue;
        var second = await harness.CreateQueueAsync(workerId: "worker-b");
        await first.EnqueueAsync("one");
        var claimed = Assert.Single(await first.ClaimAsync(1, TimeSpan.FromMilliseconds(200), CancellationToken.None));
        await Task.Delay(400);
        var reclaimed = Assert.Single(await second.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None));
        Assert.Equal(claimed.Id, reclaimed.Id);
        Assert.Equal(2, reclaimed.Attempt);
        await Assert.ThrowsAsync<InvalidOperationException>(() => first.CompleteAsync(claimed, CancellationToken.None));
        await second.CompleteAsync(reclaimed, CancellationToken.None);
    }

    [Fact]
    public async Task Partition_key_serializes_claims_and_keeps_fifo()
    {
        await using var harness = await Harness.CreateAsync();
        var queue = harness.Queue;
        await queue.EnqueueAsync("a1", new WorkItemEnqueueOptions(PartitionKey: "p"));
        await queue.EnqueueAsync("a2", new WorkItemEnqueueOptions(PartitionKey: "p"));
        await queue.EnqueueAsync("b1", new WorkItemEnqueueOptions(PartitionKey: "q"));
        var first = await queue.ClaimAsync(10, TimeSpan.FromMinutes(1), CancellationToken.None);
        Assert.Equal(["a1", "b1"], first.Select(item => item.Payload).ToArray());
        await queue.CompleteAsync(first[0], CancellationToken.None);
        var second = Assert.Single(await queue.ClaimAsync(10, TimeSpan.FromMinutes(1), CancellationToken.None));
        Assert.Equal("a2", second.Payload);
    }

    [Fact]
    public async Task Deduplication_returns_the_active_id_and_can_be_reused_after_complete()
    {
        await using var harness = await Harness.CreateAsync();
        var queue = harness.Queue;
        var first = await queue.EnqueueAsync("one", new WorkItemEnqueueOptions(DeduplicationKey: "d1"));
        var duplicate = await queue.EnqueueAsync("two", new WorkItemEnqueueOptions(DeduplicationKey: "d1"));
        Assert.Equal(first, duplicate);
        var claimed = Assert.Single(await queue.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None));
        await queue.CompleteAsync(claimed, CancellationToken.None);
        var reused = await queue.EnqueueAsync("three", new WorkItemEnqueueOptions(DeduplicationKey: "d1"));
        Assert.NotEqual(first, reused);
    }

    [Fact]
    public async Task Headers_round_trip_and_enqueue_injects_traceparent()
    {
        await using var harness = await Harness.CreateAsync();
        var queue = harness.Queue;
        var headers = new Dictionary<string, string> { ["correlation"] = "abc" };
        await queue.EnqueueAsync("plain", new WorkItemEnqueueOptions(Headers: headers));
        var claimed = Assert.Single(await queue.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None));
        Assert.Equal("abc", claimed.Headers?["correlation"]);
        await queue.CompleteAsync(claimed, CancellationToken.None);

        using var activity = new Activity("producer").Start();
        activity.TraceStateString = "rojo=1";
        await queue.EnqueueAsync("traced");
        claimed = Assert.Single(await queue.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None));
        Assert.Equal(activity.Id, claimed.Headers?["traceparent"]);
        Assert.Equal("rojo=1", claimed.Headers?["tracestate"]);
    }

    [Fact]
    public async Task Concurrent_producers_and_consumers_do_not_lose_or_duplicate_completions()
    {
        await using var harness = await Harness.CreateAsync();
        const int producers = 4;
        const int perProducer = 20;
        var produced = 0;
        var completed = 0;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var producerTasks = Enumerable.Range(0, producers).Select(index => Task.Run(async () =>
        {
            var queue = await harness.CreateQueueAsync(workerId: "p" + index);
            for (var item = 0; item < perProducer; item++)
            {
                await queue.EnqueueAsync($"p{index}-{item}");
                Interlocked.Increment(ref produced);
            }
        })).ToArray();

        var consumerTasks = Enumerable.Range(0, 3).Select(index => Task.Run(async () =>
        {
            var queue = await harness.CreateQueueAsync(workerId: "c" + index);
            while (Volatile.Read(ref completed) < producers * perProducer)
            {
                var batch = await queue.ClaimAsync(4, TimeSpan.FromSeconds(5), CancellationToken.None);
                foreach (var item in batch)
                {
                    lock (seen)
                    {
                        Assert.True(seen.Add(item.Id));
                    }

                    await queue.CompleteAsync(item, CancellationToken.None);
                    Interlocked.Increment(ref completed);
                }

                if (batch.Count == 0)
                {
                    await Task.Delay(10);
                }
            }
        })).ToArray();

        await Task.WhenAll(producerTasks);
        var consumers = Task.WhenAll(consumerTasks);
        var finished = await Task.WhenAny(consumers, Task.Delay(TimeSpan.FromSeconds(30)));
        Assert.Same(consumers, finished);
        await consumers;
        Assert.Equal(producers * perProducer, produced);
        Assert.Equal(producers * perProducer, completed);
        Assert.Equal(producers * perProducer, seen.Count);
    }

    [Fact]
    public async Task Pending_count_getter_does_not_query_until_the_cache_is_filled()
    {
        await using var harness = await Harness.CreateAsync();
        var queue = harness.Queue;
        Assert.Null(queue.PendingCount);
        await queue.EnqueueAsync("one");
        Assert.Equal(1, await queue.GetPendingCountAsync(CancellationToken.None));
        Assert.Equal(1, queue.PendingCount);
    }

    private sealed class Harness : IAsyncDisposable
    {
        private readonly string _path;

        private Harness(string path, SqlQueueOptions options, SqlWorkQueue<string> queue)
        {
            _path = path;
            Options = options;
            Queue = queue;
        }

        public SqlQueueOptions Options { get; }

        public SqlWorkQueue<string> Queue { get; }

        public static async Task<Harness> CreateAsync()
        {
            var path = Path.Combine(Path.GetTempPath(), "wk-sql-queue-" + Guid.NewGuid().ToString("N") + ".db");
            var options = new SqlQueueOptions
            {
                ConnectionString = "Data Source=" + path,
                WorkerId = "worker-a",
                PendingCountCacheDuration = TimeSpan.Zero,
            };
            var queue = Create(options);
            await queue.EnsureSchemaAsync();
            return new Harness(path, options, queue);
        }

        public Task<SqlWorkQueue<string>> CreateQueueAsync(string? workerId = null)
        {
            var options = new SqlQueueOptions
            {
                ConnectionString = Options.ConnectionString,
                WorkerId = workerId ?? Options.WorkerId,
                DeleteOnComplete = Options.DeleteOnComplete,
                PendingCountCacheDuration = TimeSpan.Zero,
            };
            return Task.FromResult(Create(options));
        }

        public ValueTask DisposeAsync()
        {
            SqliteConnection.ClearAllPools();
            TryDelete(_path);
            TryDelete(_path + "-wal");
            TryDelete(_path + "-shm");
            return ValueTask.CompletedTask;
        }

        private static SqlWorkQueue<string> Create(SqlQueueOptions options) =>
            new(new SqliteDialect(), new JsonWorkItemSerializer<string>(SqlQueueTestJsonContext.Default.String), options);

        private static void TryDelete(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (IOException)
            {
            }
        }
    }
}
