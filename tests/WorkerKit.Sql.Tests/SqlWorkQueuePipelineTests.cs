using Microsoft.Data.Sqlite;
using WorkerKit.Abstractions.Pipeline;
using WorkerKit.Abstractions.Queues;
using WorkerKit.Hosting.Pipeline;
using WorkerKit.Sql.Queues;
using WorkerKit.Sql.Sqlite;

namespace WorkerKit.Sql.Tests;

public sealed class SqlWorkQueuePipelineTests
{
    [Fact]
    public async Task MaxPendingItems_rejects_excess_enqueues_and_works_with_MessageRouter()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"wk-sql-cap-{Guid.NewGuid():N}.db");
        try
        {
            var options = new SqlQueueOptions
            {
                QueueName = "bounded-sql",
                ConnectionString = $"Data Source={dbPath}",
                MaxPendingItems = 2,
            };
            var queue = new SqlWorkQueue<string>(
                new SqliteDialect(),
                new JsonWorkItemSerializer<string>(SqlQueueTestJsonContext.Default.String),
                options);

            await queue.EnqueueAsync("one");
            await queue.EnqueueAsync("two");

            // 3rd single enqueue throws WorkQueueFullException
            var ex = await Assert.ThrowsAsync<WorkQueueFullException>(() => queue.EnqueueAsync("three"));
            Assert.Equal("bounded-sql", ex.QueueName);
            Assert.Equal(2, ex.MaxPendingItems);

            // MessageRouter maps WorkQueueFullException cleanly to DroppedWrite
            var router = new MessageRouter<string>(
            [
                new MessageRoute<string>("sql-route", queue, deliveryMode: MessageDeliveryMode.BestEffort),
            ]);
            var results = await router.RouteAsync("overflow");
            var r = Assert.Single(results);
            Assert.False(r.Delivered);
            Assert.Equal(MessageEnqueueResult.DroppedWrite, r.Result);

            // Batch enqueue exceeding limit rolls back atomically
            var claimed = await queue.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None);
            await queue.CompleteAsync(claimed[0], CancellationToken.None);
            // Now 1 item pending; adding 2 must fail atomically and leave count at 1
            await Assert.ThrowsAsync<WorkQueueFullException>(() =>
                queue.EnqueueBatchAsync([("a", null), ("b", null)]));
            Assert.Equal(1, await queue.GetPendingCountAsync(CancellationToken.None));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { File.Delete(dbPath); } catch { }
        }
    }

    [Fact]
    public async Task CompleteBatchAsync_ReleaseBatchAsync_and_WorkQueueBatch_partial_ack_work_on_sqlite()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"wk-sql-batch-{Guid.NewGuid():N}.db");
        try
        {
            var options = new SqlQueueOptions
            {
                QueueName = "batch-sql",
                ConnectionString = $"Data Source={dbPath}",
            };
            var queue = new SqlWorkQueue<string>(
                new SqliteDialect(),
                new JsonWorkItemSerializer<string>(SqlQueueTestJsonContext.Default.String),
                options);

            await queue.EnqueueBatchAsync([("m1", null), ("m2", null), ("m3", null), ("m4", null)]);

            // Claim 4, fail index 2 ("m3"), then AcknowledgeAsync(2) -> completes m1 & m2, leaves m4 open until ReleaseRemainingAsync
            var batch = await WorkQueueBatch.ClaimAsync(queue, max: 4, TimeSpan.FromMinutes(1));
            Assert.Equal(4, batch.Items.Count);

            await batch.FailItemAsync(2, "bad payload");
            Assert.Equal(3, batch.RemainingCount);

            await batch.AcknowledgeAsync(2);
            Assert.Equal(1, batch.RemainingCount);

            await batch.ReleaseRemainingAsync();
            Assert.Equal(0, batch.RemainingCount);

            var dead = await queue.GetDeadLettersAsync();
            Assert.Single(dead);
            Assert.Equal("m3", dead[0].Payload);

            // Remaining m4 should be immediately claimable
            var next = await queue.ClaimAsync(4, TimeSpan.FromMinutes(1), CancellationToken.None);
            var remaining = Assert.Single(next);
            Assert.Equal("m4", remaining.Payload);

            await queue.CompleteBatchAsync(next, CancellationToken.None);
            Assert.Equal(0, await queue.GetPendingCountAsync(CancellationToken.None));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { File.Delete(dbPath); } catch { }
        }
    }
}
