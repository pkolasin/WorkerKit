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
        await using var container = new PostgreSqlBuilder("postgres:17").Build();
        await container.StartAsync();
        await ExerciseParallelClaimsAsync(new PostgreSqlDialect(), container.GetConnectionString());
    }

    [IntegrationFact]
    public async Task SqlServer_parallel_claims_do_not_hand_out_the_same_row()
    {
        await using var container = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();
        await container.StartAsync();
        await ExerciseParallelClaimsAsync(new SqlServerDialect(), container.GetConnectionString());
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
