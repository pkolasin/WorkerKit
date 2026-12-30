using Microsoft.Data.Sqlite;
using WorkerKit.Abstractions.Queues;
using WorkerKit.Sql.Queues;
using WorkerKit.Sql.Sqlite;

namespace WorkerKit.Sql.Tests;

public sealed class LeaseAttemptTests
{
    [Fact]
    public async Task Claim_writes_unique_lease_id_and_exposes_it_on_the_item()
    {
        await using var db = await Db.CreateAsync();
        await db.Queue.EnqueueAsync("a");
        await db.Queue.EnqueueAsync("b");
        var first = await db.Queue.ClaimAsync(2, TimeSpan.FromMinutes(1), CancellationToken.None);
        Assert.Equal(2, first.Count);
        Assert.NotNull(first[0].LeaseId);
        Assert.Equal(first[0].LeaseId, first[1].LeaseId);
        Assert.StartsWith("worker-a#", first[0].LeaseId, StringComparison.Ordinal);
        Assert.Equal(1 + 32, first[0].LeaseId!.Length - "worker-a".Length);

        await db.Queue.ReleaseAsync(first[0], TimeSpan.Zero, CancellationToken.None);
        var again = Assert.Single(await db.Queue.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None));
        Assert.NotEqual(first[0].LeaseId, again.LeaseId);
        Assert.Equal(first[0].LeaseId, (await db.LeasedByAsync(first[1].Id)));
    }

    [Fact]
    public async Task Stale_lease_id_cannot_settle_after_return_and_reclaim_by_the_same_worker()
    {
        await using var db = await Db.CreateAsync();
        await db.Queue.EnqueueAsync("a");
        var old = Assert.Single(await db.Queue.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None));
        Assert.Equal(1, old.Attempt);
        await db.Queue.ReturnUnprocessedAsync(old, TimeSpan.Zero, CancellationToken.None);
        Assert.Equal(0, await db.AttemptAsync(old.Id));

        var current = Assert.Single(await db.Queue.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None));
        Assert.Equal(1, current.Attempt);
        Assert.NotEqual(old.LeaseId, current.LeaseId);

        await Assert.ThrowsAsync<InvalidOperationException>(() => db.Queue.CompleteAsync(old, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.Queue.ReleaseAsync(old, null, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.Queue.ReturnUnprocessedAsync(old, null, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.Queue.FailAsync(old, "stale", CancellationToken.None));
        Assert.Null(await db.Queue.RenewLeaseAsync(old, TimeSpan.FromMinutes(1), CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.Queue.CompleteBatchAsync([old], CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.Queue.ReleaseBatchAsync([old], null, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.Queue.ReturnUnprocessedBatchAsync([old], null, CancellationToken.None));
        Assert.Empty(await db.Queue.RenewLeaseBatchAsync([old], TimeSpan.FromMinutes(1), CancellationToken.None));

        Assert.Equal(1, await db.AttemptAsync(old.Id));
        Assert.Equal(current.LeaseId, await db.LeasedByAsync(old.Id));
        await db.Queue.CompleteAsync(current, CancellationToken.None);
    }

    [Fact]
    public async Task Item_without_lease_id_is_stale()
    {
        await using var db = await Db.CreateAsync();
        await db.Queue.EnqueueAsync("a");
        var claimed = Assert.Single(await db.Queue.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None));
        var copy = claimed with { LeaseId = null };
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.Queue.CompleteAsync(copy, CancellationToken.None));
        Assert.Null(await db.Queue.RenewLeaseAsync(copy, TimeSpan.FromMinutes(1), CancellationToken.None));
        await db.Queue.CompleteAsync(claimed, CancellationToken.None);
    }

    [Fact]
    public async Task Release_keeps_attempt_and_unprocessed_return_gives_it_back_not_below_zero()
    {
        await using var db = await Db.CreateAsync();
        await db.Queue.EnqueueAsync("a");
        var claimed = Assert.Single(await db.Queue.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None));
        await db.Queue.ReleaseAsync(claimed, TimeSpan.Zero, CancellationToken.None);
        Assert.Equal(1, await db.AttemptAsync(claimed.Id));

        claimed = Assert.Single(await db.Queue.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None));
        Assert.Equal(2, claimed.Attempt);
        await db.Queue.ReturnUnprocessedAsync(claimed, TimeSpan.Zero, CancellationToken.None);
        Assert.Equal(1, await db.AttemptAsync(claimed.Id));

        await db.SetAttemptAsync(claimed.Id, 0);
        claimed = Assert.Single(await db.Queue.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None));
        Assert.Equal(1, claimed.Attempt);
        await db.Queue.ReturnUnprocessedBatchAsync([claimed], TimeSpan.Zero, CancellationToken.None);
        Assert.Equal(0, await db.AttemptAsync(claimed.Id));
    }

    [Fact]
    public async Task Mixed_claim_batch_settles_each_item_by_its_own_lease_id()
    {
        await using var db = await Db.CreateAsync();
        await db.Queue.EnqueueAsync("a");
        var a = Assert.Single(await db.Queue.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None));
        await db.Queue.EnqueueAsync("b");
        var b = Assert.Single(await db.Queue.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None));
        Assert.NotEqual(a.LeaseId, b.LeaseId);

        var renewed = await db.Queue.RenewLeaseBatchAsync([a, b], TimeSpan.FromMinutes(2), CancellationToken.None);
        Assert.Equal(2, renewed.Count);

        await db.Queue.ReturnUnprocessedBatchAsync([a, b], TimeSpan.Zero, CancellationToken.None);
        Assert.Equal(0, await db.AttemptAsync(a.Id));
        Assert.Equal(0, await db.AttemptAsync(b.Id));

        var reclaimed = await db.Queue.ClaimAsync(2, TimeSpan.FromMinutes(1), CancellationToken.None);
        Assert.Equal(2, reclaimed.Count);
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.Queue.CompleteBatchAsync([a, reclaimed[0]], CancellationToken.None));
        await db.Queue.CompleteBatchAsync(reclaimed, CancellationToken.None);
    }

    [Fact]
    public async Task Expired_lease_keeps_attempt_and_old_lease_id_is_stale()
    {
        await using var db = await Db.CreateAsync();
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(new DateTimeOffset(2026, 12, 30, 8, 0, 0, TimeSpan.Zero));
        var queue = db.CreateQueue(time);
        await queue.EnqueueAsync("a");
        var crashed = Assert.Single(await queue.ClaimAsync(1, TimeSpan.FromSeconds(30), CancellationToken.None));
        time.Advance(TimeSpan.FromSeconds(31));
        var next = Assert.Single(await queue.ClaimAsync(1, TimeSpan.FromSeconds(30), CancellationToken.None));
        Assert.Equal(2, next.Attempt);
        await Assert.ThrowsAsync<InvalidOperationException>(() => queue.CompleteAsync(crashed, CancellationToken.None));
        Assert.Null(await queue.RenewLeaseAsync(crashed, TimeSpan.FromSeconds(30), CancellationToken.None));
        await queue.CompleteAsync(next, CancellationToken.None);
    }

    [Fact]
    public async Task Requeue_from_quarantine_resets_attempt_to_zero()
    {
        await using var db = await Db.CreateAsync();
        await db.Queue.EnqueueAsync("a");
        var claimed = Assert.Single(await db.Queue.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None));
        await db.Queue.FailAsync(claimed, "poison", CancellationToken.None);
        Assert.True(await db.Queue.RequeueDeadLetterAsync(claimed.Id));
        Assert.Equal(0, await db.AttemptAsync(claimed.Id));
        var again = Assert.Single(await db.Queue.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None));
        Assert.Equal(1, again.Attempt);
    }

    [Fact]
    public async Task Old_version_fencing_does_not_match_a_new_lease_id()
    {
        await using var db = await Db.CreateAsync();
        await db.Queue.EnqueueAsync("a");
        var claimed = Assert.Single(await db.Queue.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None));

        // An older replica fences with leased_by = worker id and attempt.
        var oldStyle = await db.ExecuteAsync(
            "UPDATE worker_kit_queue_item SET status = 'pending', lease_until = NULL, leased_by = NULL WHERE id = @Id AND leased_by = @Worker AND attempt = @Attempt",
            ("Id", claimed.Id),
            ("Worker", "worker-a"),
            ("Attempt", claimed.Attempt));
        Assert.Equal(0, oldStyle);

        // A lease written by an older replica stores the bare worker id. The new fence does not match it.
        await db.ExecuteAsync("UPDATE worker_kit_queue_item SET leased_by = 'worker-a' WHERE id = @Id", ("Id", claimed.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.Queue.CompleteAsync(claimed, CancellationToken.None));
        var asOldHolder = claimed with { LeaseId = "worker-a" };
        await db.Queue.CompleteAsync(asOldHolder, CancellationToken.None);
    }

    [Fact]
    public async Task Worker_id_longer_than_the_lease_id_limit_is_rejected()
    {
        await using var db = await Db.CreateAsync();
        var ok = new string('w', SqlWorkQueue<string>.MaxWorkerIdLength);
        _ = db.CreateQueue(TimeProvider.System, ok);
        var tooLong = ok + "w";
        var ex = Assert.Throws<ArgumentException>(() => db.CreateQueue(TimeProvider.System, tooLong));
        Assert.Contains("WorkerId", ex.Message, StringComparison.Ordinal);
    }

    private sealed class Db : IAsyncDisposable
    {
        private readonly string _path;

        private Db(string path, SqlQueueOptions options, SqlWorkQueue<string> queue)
        {
            _path = path;
            Options = options;
            Queue = queue;
        }

        public SqlQueueOptions Options { get; }

        public SqlWorkQueue<string> Queue { get; }

        public static async Task<Db> CreateAsync()
        {
            var path = Path.Combine(Path.GetTempPath(), "wk-lease-" + Guid.NewGuid().ToString("N") + ".db");
            var options = new SqlQueueOptions
            {
                ConnectionString = "Data Source=" + path,
                WorkerId = "worker-a",
                PendingCountCacheDuration = TimeSpan.Zero,
            };
            var queue = new SqlWorkQueue<string>(new SqliteDialect(), new JsonWorkItemSerializer<string>(SqlQueueTestJsonContext.Default.String), options);
            await queue.EnsureSchemaAsync();
            return new Db(path, options, queue);
        }

        public SqlWorkQueue<string> CreateQueue(TimeProvider time, string? workerId = null) =>
            new(
                new SqliteDialect(),
                new JsonWorkItemSerializer<string>(SqlQueueTestJsonContext.Default.String),
                new SqlQueueOptions
                {
                    ConnectionString = Options.ConnectionString,
                    WorkerId = workerId ?? Options.WorkerId,
                    PendingCountCacheDuration = TimeSpan.Zero,
                },
                time: time);

        public async Task<int> AttemptAsync(string id) =>
            Convert.ToInt32(await ScalarAsync("SELECT attempt FROM worker_kit_queue_item WHERE id = @Id", ("Id", id)), System.Globalization.CultureInfo.InvariantCulture);

        public async Task<string?> LeasedByAsync(string id)
        {
            var value = await ScalarAsync("SELECT leased_by FROM worker_kit_queue_item WHERE id = @Id", ("Id", id));
            return value is null or DBNull ? null : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
        }

        public Task SetAttemptAsync(string id, int attempt) =>
            ExecuteAsync("UPDATE worker_kit_queue_item SET attempt = @Attempt WHERE id = @Id", ("Id", id), ("Attempt", attempt));

        public async Task<int> ExecuteAsync(string sql, params (string Name, object? Value)[] parameters)
        {
            await using var connection = new SqliteConnection(Options.ConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            foreach (var (name, value) in parameters)
            {
                command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            }

            return await command.ExecuteNonQueryAsync();
        }

        private async Task<object?> ScalarAsync(string sql, params (string Name, object? Value)[] parameters)
        {
            await using var connection = new SqliteConnection(Options.ConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            foreach (var (name, value) in parameters)
            {
                command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            }

            return await command.ExecuteScalarAsync();
        }

        public ValueTask DisposeAsync()
        {
            SqliteConnection.ClearAllPools();
            try
            {
                File.Delete(_path);
            }
            catch (IOException)
            {
            }

            return ValueTask.CompletedTask;
        }
    }
}
