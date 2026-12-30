using WorkerKit.Abstractions.Queues;
using WorkerKit.Hosting.Queues;

namespace WorkerKit.Hosting.Tests;

public sealed class LeaseAttemptMemoryTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 30, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Return_and_reclaim_repeats_attempt_and_rejects_the_old_lease_id()
    {
        var queue = new InMemoryWorkQueue<string>(new ManualTime(Start), "probe");
        queue.Enqueue("one");
        var first = Assert.Single(await queue.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None));
        Assert.NotNull(first.LeaseId);
        await queue.ReturnUnprocessedAsync(first, null, CancellationToken.None);

        var second = Assert.Single(await queue.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None));
        Assert.Equal(first.Attempt, second.Attempt);
        Assert.NotEqual(first.LeaseId, second.LeaseId);

        await Assert.ThrowsAsync<InvalidOperationException>(() => queue.CompleteAsync(first, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => queue.ReleaseAsync(first, null, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => queue.FailAsync(first, "stale", CancellationToken.None));
        Assert.Null(await queue.RenewLeaseAsync(first, TimeSpan.FromMinutes(1), CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => queue.CompleteAsync(first with { LeaseId = null }, CancellationToken.None));
        await queue.CompleteAsync(second, CancellationToken.None);
    }

    [Fact]
    public async Task Release_keeps_the_attempt_and_unprocessed_return_decrements_it()
    {
        var queue = new InMemoryWorkQueue<string>(new ManualTime(Start), "probe");
        queue.Enqueue("one");
        var item = Assert.Single(await queue.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None));
        await queue.ReleaseAsync(item, null, CancellationToken.None);
        item = Assert.Single(await queue.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None));
        Assert.Equal(2, item.Attempt);

        await queue.ReturnUnprocessedBatchAsync([item], null, CancellationToken.None);
        item = Assert.Single(await queue.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None));
        Assert.Equal(2, item.Attempt);
    }

    [Fact]
    public async Task Mixed_claims_renew_and_return_by_their_own_lease_ids()
    {
        var queue = new InMemoryWorkQueue<string>(new ManualTime(Start), "probe");
        queue.Enqueue("a");
        var a = Assert.Single(await queue.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None));
        queue.Enqueue("b");
        var b = Assert.Single(await queue.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None));
        Assert.NotEqual(a.LeaseId, b.LeaseId);
        var renewed = await queue.RenewLeaseBatchAsync([a, b], TimeSpan.FromMinutes(2), CancellationToken.None);
        Assert.Equal(2, renewed.Count);
    }

    private sealed class ManualTime(DateTimeOffset utcNow) : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = utcNow;

        public override DateTimeOffset GetUtcNow() => UtcNow;
    }
}
