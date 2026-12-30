using Testcontainers.MsSql;
using Testcontainers.PostgreSql;
using WorkerKit.Sql.PostgreSql;
using WorkerKit.Sql.Queues;
using WorkerKit.Sql.SqlServer;

namespace WorkerKit.Sql.Tests;

[Trait("Category", "Integration")]
public sealed class SqlQueueIntegrationTests
{
    [IntegrationFact]
    public async Task PostgreSQL_parallel_claims_do_not_hand_out_the_same_row()
    {
        await using var container = await IntegrationServer.StartPostgreSqlAsync();
        await ExerciseParallelClaimsAsync(new PostgreSqlDialect(), container.ConnectionString);
    }

    [IntegrationFact]
    public async Task SqlServer_parallel_claims_do_not_hand_out_the_same_row()
    {
        await using var container = await IntegrationServer.StartSqlServerAsync();
        await ExerciseParallelClaimsAsync(new SqlServerDialect(), container.ConnectionString);
    }

    [IntegrationFact]
    public async Task PostgreSQL_RenewLeaseBatchAsync_renews_held_items_and_omits_lost_items()
    {
        await using var container = await IntegrationServer.StartPostgreSqlAsync();
        await ExerciseRenewLeaseBatchAsync(new PostgreSqlDialect(), container.ConnectionString);
    }

    [IntegrationFact]
    public async Task SqlServer_RenewLeaseBatchAsync_renews_held_items_and_omits_lost_items()
    {
        await using var container = await IntegrationServer.StartSqlServerAsync();
        await ExerciseRenewLeaseBatchAsync(new SqlServerDialect(), container.ConnectionString);
    }

    [IntegrationFact]
    public async Task PostgreSQL_lease_ids_and_attempt_counting()
    {
        await using var container = await IntegrationServer.StartPostgreSqlAsync();
        await LeaseAttemptScenario.RunAsync(new PostgreSqlDialect(), container.ConnectionString);
    }

    [IntegrationFact]
    public async Task SqlServer_lease_ids_and_attempt_counting()
    {
        await using var container = await IntegrationServer.StartSqlServerAsync();
        await LeaseAttemptScenario.RunAsync(new SqlServerDialect(), container.ConnectionString);
    }

    private static async Task ExerciseRenewLeaseBatchAsync(IWorkerKitSqlDialect dialect, string connectionString)
    {
        var serializer = new JsonWorkItemSerializer<string>(SqlQueueTestJsonContext.Default.String);
        var queueName = "renew" + Guid.NewGuid().ToString("N")[..8];
        var queueA = new SqlWorkQueue<string>(
            dialect,
            serializer,
            new SqlQueueOptions
            {
                ConnectionString = connectionString,
                QueueName = queueName,
                WorkerId = "worker-a",
            });
        var queueB = new SqlWorkQueue<string>(
            dialect,
            serializer,
            new SqlQueueOptions
            {
                ConnectionString = connectionString,
                QueueName = queueName,
                WorkerId = "worker-b",
            });

        await queueA.EnsureSchemaAsync();
        for (var i = 0; i < 5; i++)
        {
            await queueA.EnqueueAsync("item-" + i);
        }

        var claimed = await queueA.ClaimAsync(5, TimeSpan.FromMinutes(1), CancellationToken.None);
        Assert.Equal(5, claimed.Count);
        await queueA.CompleteAsync(claimed[0], CancellationToken.None);

        var renewed = await queueA.RenewLeaseBatchAsync(claimed, TimeSpan.FromMinutes(2), CancellationToken.None);
        Assert.Equal(4, renewed.Count);
        Assert.False(renewed.ContainsKey(claimed[0].Id));
        for (var i = 1; i < 5; i++)
        {
            Assert.True(renewed.ContainsKey(claimed[i].Id));
        }

        // The lease id identifies the claim. A copy carrying another lease id cannot renew, even with the same attempt.
        var foreign = claimed.Select(item => item with { LeaseId = "worker-b#" + Guid.NewGuid().ToString("N") }).ToArray();
        var wrongWorker = await queueB.RenewLeaseBatchAsync(foreign, TimeSpan.FromMinutes(2), CancellationToken.None);
        Assert.Empty(wrongWorker);
    }

    private static async Task ExerciseParallelClaimsAsync(IWorkerKitSqlDialect dialect, string connectionString)
    {
        var options = new SqlQueueOptions
        {
            ConnectionString = connectionString,
            QueueName = "q" + Guid.NewGuid().ToString("N")[..8],
            WorkerId = "setup",
        };
        var serializer = new JsonWorkItemSerializer<string>(SqlQueueTestJsonContext.Default.String);
        var setup = new SqlWorkQueue<string>(dialect, serializer, options);
        await setup.EnsureSchemaAsync();
        for (var index = 0; index < 20; index++)
        {
            await setup.EnqueueAsync("item-" + index);
        }

        var claimed = new HashSet<string>(StringComparer.Ordinal);
        var workers = Enumerable.Range(0, 4).Select(index => Task.Run(async () =>
        {
            var queue = new SqlWorkQueue<string>(
                dialect,
                serializer,
                new SqlQueueOptions
                {
                    ConnectionString = connectionString,
                    QueueName = options.QueueName,
                    WorkerId = "w" + index,
                });
            var local = new List<string>();
            while (true)
            {
                var batch = await queue.ClaimAsync(3, TimeSpan.FromMinutes(1), CancellationToken.None);
                if (batch.Count == 0)
                {
                    break;
                }

                foreach (var item in batch)
                {
                    local.Add(item.Id);
                    await queue.CompleteAsync(item, CancellationToken.None);
                }
            }

            return local;
        })).ToArray();

        foreach (var ids in await Task.WhenAll(workers))
        {
            foreach (var id in ids)
            {
                Assert.True(claimed.Add(id));
            }
        }

        Assert.Equal(20, claimed.Count);
    }
}
