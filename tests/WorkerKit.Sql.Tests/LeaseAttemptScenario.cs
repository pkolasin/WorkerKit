using System.Data.Common;
using System.Globalization;
using WorkerKit.Abstractions.Queues;
using WorkerKit.Sql.Queues;

namespace WorkerKit.Sql.Tests;

/// <summary>Lease id and attempt counting scenario shared by SQLite, PostgreSQL, and SQL Server.</summary>
internal static class LeaseAttemptScenario
{
    public static async Task RunAsync(IWorkerKitSqlDialect dialect, string connectionString)
    {
        var serializer = new JsonWorkItemSerializer<string>(SqlQueueTestJsonContext.Default.String);
        var queueName = "lease" + Guid.NewGuid().ToString("N")[..10];
        SqlWorkQueue<string> Create() => new(
            dialect,
            serializer,
            new SqlQueueOptions
            {
                ConnectionString = connectionString,
                QueueName = queueName,
                WorkerId = "worker-a",
                PendingCountCacheDuration = TimeSpan.Zero,
            });

        var queue = Create();
        await queue.EnsureSchemaAsync();
        var db = new Probe(dialect, connectionString);

        // Claim writes and returns the lease id. One claim shares one lease id.
        await queue.EnqueueAsync("a");
        await queue.EnqueueAsync("b");
        var first = await queue.ClaimAsync(2, TimeSpan.FromMinutes(5), CancellationToken.None);
        Assert.Equal(2, first.Count);
        Assert.NotNull(first[0].LeaseId);
        Assert.StartsWith("worker-a#", first[0].LeaseId, StringComparison.Ordinal);
        Assert.Equal(first[0].LeaseId, first[1].LeaseId);
        Assert.Equal(first[0].LeaseId, await db.LeasedByAsync(first[0].Id));
        Assert.Equal(1, first[0].Attempt);

        // Release keeps the attempt. Unprocessed return gives it back.
        await queue.ReleaseAsync(first[0], TimeSpan.Zero, CancellationToken.None);
        Assert.Equal(1, await db.AttemptAsync(first[0].Id));
        await queue.ReturnUnprocessedAsync(first[1], TimeSpan.Zero, CancellationToken.None);
        Assert.Equal(0, await db.AttemptAsync(first[1].Id));

        // Stale lease id after return and re-claim by the same queue instance. The attempt number repeats.
        var old = first[1];
        var reclaimed = await queue.ClaimAsync(2, TimeSpan.FromMinutes(5), CancellationToken.None);
        Assert.Equal(2, reclaimed.Count);
        var current = Assert.Single(reclaimed, item => item.Id == old.Id);
        Assert.Equal(1, current.Attempt);
        Assert.NotEqual(old.LeaseId, current.LeaseId);
        Assert.All(reclaimed, item => Assert.Equal(current.LeaseId, item.LeaseId));

        await Assert.ThrowsAsync<InvalidOperationException>(() => queue.CompleteAsync(old, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => queue.ReleaseAsync(old, null, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => queue.ReturnUnprocessedAsync(old, null, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => queue.FailAsync(old, "stale", CancellationToken.None));
        Assert.Null(await queue.RenewLeaseAsync(old, TimeSpan.FromMinutes(5), CancellationToken.None));
        Assert.Empty(await queue.RenewLeaseBatchAsync([old], TimeSpan.FromMinutes(5), CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => queue.CompleteAsync(current with { LeaseId = null }, CancellationToken.None));
        Assert.Equal(current.LeaseId, await db.LeasedByAsync(old.Id));
        Assert.Equal(1, await db.AttemptAsync(old.Id));

        // Items from different claims: batch renew, batch return, batch release, batch complete.
        var other = Assert.Single(reclaimed, item => item.Id != old.Id);
        await queue.EnqueueAsync("c");
        var third = Assert.Single(await queue.ClaimAsync(1, TimeSpan.FromMinutes(5), CancellationToken.None));
        Assert.NotEqual(current.LeaseId, third.LeaseId);

        var mixed = new[] { current, other, third };
        var renewed = await queue.RenewLeaseBatchAsync(mixed, TimeSpan.FromMinutes(10), CancellationToken.None);
        Assert.Equal(3, renewed.Count);
        var renewedWithoutOld = await queue.RenewLeaseBatchAsync([old, third], TimeSpan.FromMinutes(10), CancellationToken.None);
        Assert.False(renewedWithoutOld.ContainsKey(old.Id));
        Assert.True(renewedWithoutOld.ContainsKey(third.Id));

        await queue.ReturnUnprocessedBatchAsync([current, third], TimeSpan.Zero, CancellationToken.None);
        Assert.Equal(0, await db.AttemptAsync(current.Id));
        Assert.Equal(0, await db.AttemptAsync(third.Id));
        Assert.Equal(2, other.Attempt);
        await queue.ReleaseBatchAsync([other], TimeSpan.Zero, CancellationToken.None);
        Assert.Equal(2, await db.AttemptAsync(other.Id));

        var again = await queue.ClaimAsync(3, TimeSpan.FromMinutes(5), CancellationToken.None);
        Assert.Equal(3, again.Count);
        Assert.All(again, item => Assert.Equal(again[0].LeaseId, item.LeaseId));
        await Assert.ThrowsAsync<InvalidOperationException>(() => queue.CompleteBatchAsync([old, again[0]], CancellationToken.None));

        await queue.EnqueueAsync("d");
        var separate = Assert.Single(await queue.ClaimAsync(1, TimeSpan.FromMinutes(5), CancellationToken.None));
        Assert.NotEqual(again[0].LeaseId, separate.LeaseId);
        var completeMixed = again.Append(separate).ToArray();
        await queue.CompleteBatchAsync(completeMixed, CancellationToken.None);
        foreach (var item in completeMixed)
        {
            Assert.Null(await db.LeasedByAsync(item.Id, allowMissing: true));
        }

        // More items than one renewal chunk (200) and than SQL Server's 2100-parameter limit would allow in one statement.
        const int large = 1000;
        await queue.EnqueueBatchAsync(Enumerable.Range(0, large).Select(i => ("bulk-" + i, (WorkItemEnqueueOptions?)null)).ToArray());
        var bulk = await queue.ClaimAsync(large, TimeSpan.FromMinutes(5), CancellationToken.None);
        Assert.Equal(large, bulk.Count);
        var bulkRenewed = await queue.RenewLeaseBatchAsync(bulk, TimeSpan.FromMinutes(10), CancellationToken.None);
        Assert.Equal(large, bulkRenewed.Count);
        var bulkStale = bulk.Select(item => item with { LeaseId = "worker-a#" + Guid.NewGuid().ToString("N") }).ToArray();
        Assert.Empty(await queue.RenewLeaseBatchAsync(bulkStale, TimeSpan.FromMinutes(10), CancellationToken.None));
        await queue.ReturnUnprocessedBatchAsync(bulk, TimeSpan.Zero, CancellationToken.None);
        foreach (var item in bulk)
        {
            Assert.Equal(0, await db.AttemptAsync(item.Id));
        }

        var bulkAgain = await queue.ClaimAsync(large, TimeSpan.FromMinutes(5), CancellationToken.None);
        Assert.Equal(large, bulkAgain.Count);
        Assert.All(bulkAgain, item => Assert.Equal(1, item.Attempt));
        await queue.CompleteBatchAsync(bulkAgain, CancellationToken.None);

        // Dead-letter and requeue.
        await queue.EnqueueAsync("poison");
        var poison = Assert.Single(await queue.ClaimAsync(1, TimeSpan.FromMinutes(5), CancellationToken.None));
        await queue.FailAsync(poison, "poison", CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => queue.FailAsync(poison, "again", CancellationToken.None));
        var dead = Assert.Single(await queue.GetDeadLettersAsync());
        Assert.Equal(poison.Id, dead.Id);
        Assert.Equal("poison", dead.Reason);
        Assert.True(await queue.RequeueDeadLetterAsync(poison.Id));
        Assert.Equal(0, await db.AttemptAsync(poison.Id));
        var afterRequeue = Assert.Single(await queue.ClaimAsync(1, TimeSpan.FromMinutes(5), CancellationToken.None));
        Assert.Equal(1, afterRequeue.Attempt);
        Assert.NotEqual(poison.LeaseId, afterRequeue.LeaseId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => queue.CompleteAsync(poison, CancellationToken.None));
        await queue.CompleteAsync(afterRequeue, CancellationToken.None);
        Assert.Empty(await queue.ClaimAsync(1, TimeSpan.FromMinutes(5), CancellationToken.None));
    }

    private sealed class Probe(IWorkerKitSqlDialect dialect, string connectionString)
    {
        public async Task<int> AttemptAsync(string id) =>
            Convert.ToInt32(await ScalarAsync("attempt", id), CultureInfo.InvariantCulture);

        public async Task<string?> LeasedByAsync(string id, bool allowMissing = false)
        {
            var value = await ScalarAsync("leased_by", id, allowMissing);
            return value is null or DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        private async Task<object?> ScalarAsync(string column, string id, bool allowMissing = false)
        {
            await using DbConnection connection = dialect.CreateConnection(connectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT {dialect.QuoteIdentifier(column)} FROM {dialect.QuoteIdentifier("worker_kit_queue_item")} WHERE {dialect.QuoteIdentifier("id")} = @Id";
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@Id";
            parameter.Value = id;
            command.Parameters.Add(parameter);
            var value = await command.ExecuteScalarAsync();
            if (!allowMissing && value is null)
            {
                Assert.Fail($"Row {id} was not found.");
            }

            return value;
        }
    }
}
