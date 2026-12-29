using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using WorkerKit.Abstractions.Options;
using WorkerKit.Abstractions.Queues;
using WorkerKit.Abstractions.Workers;
using WorkerKit.Hosting.Configuration;
using WorkerKit.Hosting.Health;
using WorkerKit.Hosting.Pipeline;
using WorkerKit.Hosting.Queues;
using WorkerKit.Hosting.Telemetry;
using WorkerKit.Hosting.Validation;
using WorkerKit.Hosting.Workers;

namespace WorkerKit.Hosting.Tests;

public sealed class QueueLeaseRenewalTests
{
    [Fact]
    public void QueueWorkerOptions_binding_and_validation_enforce_AutoRenewLease_and_MaxRenewalDuration()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Queue:jobs:Enabled"] = "true",
                ["Queue:jobs:LeaseDuration"] = "00:00:30",
                ["Queue:jobs:AutoRenewLease"] = "true",
                ["Queue:jobs:MaxRenewalDuration"] = "00:10:00",
            })
            .Build();

        var options = new QueueWorkerOptions();
        Assert.False(options.AutoRenewLease);
        Assert.Equal(TimeSpan.FromHours(1), options.MaxRenewalDuration);

        OptionsBinding.Bind(options, config.GetSection("Queue:jobs"));
        Assert.True(options.AutoRenewLease);
        Assert.Equal(TimeSpan.FromMinutes(10), options.MaxRenewalDuration);

        var validator = new QueueWorkerOptionsValidator(new StaticOptionsMonitor<HealthOptions>(new HealthOptions()));
        Assert.True(validator.Validate("jobs", options).Succeeded);

        // MaxRenewalDuration must always be positive
        options.MaxRenewalDuration = TimeSpan.Zero;
        options.AutoRenewLease = false;
        var nonPositiveMax = validator.Validate("jobs", options);
        Assert.True(nonPositiveMax.Failed);
        Assert.Contains(nonPositiveMax.Failures!, f => f.Contains("MaxRenewalDuration", StringComparison.Ordinal));

        // Disabled allows short LeaseDuration and LeaseDuration >= MaxRenewalDuration
        options.AutoRenewLease = false;
        options.LeaseDuration = TimeSpan.FromSeconds(1);
        options.MaxRenewalDuration = TimeSpan.FromSeconds(1);
        Assert.True(validator.Validate("jobs", options).Succeeded);

        // Enabled enforces minimum LeaseDuration (3s) and MaxRenewalDuration > LeaseDuration
        options.AutoRenewLease = true;
        options.LeaseDuration = TimeSpan.FromSeconds(2);
        options.MaxRenewalDuration = TimeSpan.FromSeconds(2);
        var invalidEnabled = validator.Validate("jobs", options);
        Assert.True(invalidEnabled.Failed);
        Assert.Contains(invalidEnabled.Failures!, f => f.Contains("LeaseDuration", StringComparison.Ordinal));
        Assert.Contains(invalidEnabled.Failures!, f => f.Contains("MaxRenewalDuration", StringComparison.Ordinal));
    }

    [Fact]
    public async Task IWorkQueue_defaults_SupportsLeaseRenewal_false_and_RenewLeaseBatchAsync_loops_RenewLeaseAsync()
    {
        IWorkQueue<string> defaultQueue = new MinimalUnsupportedQueue();
        Assert.False(defaultQueue.SupportsLeaseRenewal);

        var item1 = new WorkItem<string>("id-1", "p1", 1, DateTimeOffset.UtcNow.AddMinutes(1));
        var item2 = new WorkItem<string>("id-2", "p2", 1, DateTimeOffset.UtcNow.AddMinutes(1));
        var defaultRenewed = await defaultQueue.RenewLeaseBatchAsync([item1, item2], TimeSpan.FromSeconds(30), CancellationToken.None);
        Assert.Empty(defaultRenewed);

        IWorkQueue<string> singleRenewQueue = new SingleRenewOnlyQueue("id-1");
        var renewed = await singleRenewQueue.RenewLeaseBatchAsync([item1, item2], TimeSpan.FromSeconds(30), CancellationToken.None);
        Assert.Single(renewed);
        Assert.True(renewed.ContainsKey("id-1"));
        Assert.False(renewed.ContainsKey("id-2"));
    }

    [Fact]
    public async Task InMemoryWorkQueue_RenewLeaseBatchAsync_and_WorkQueueBatch_RenewLeaseAsync_update_copies_and_settle()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 8, 0, 0, TimeSpan.Zero));
        var queue = new InMemoryWorkQueue<string>(time, "mem-renew");
        Assert.True(queue.SupportsLeaseRenewal);

        await queue.EnqueueAsync("a");
        await queue.EnqueueAsync("b");
        await queue.EnqueueAsync("c");

        var batch = await WorkQueueBatch.ClaimAsync(queue, 3, TimeSpan.FromSeconds(30));
        var originalUntil = batch.Items[0].LeaseUntil;

        time.Advance(TimeSpan.FromSeconds(10));
        var renewed = await batch.RenewLeaseAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(3, renewed.Count);
        Assert.All(batch.Items, i => Assert.True(i.LeaseUntil > originalUntil));

        // Fail one item, renew remaining 2, then acknowledge 1 and release 1
        await batch.FailItemAsync(0, "bad-a");
        time.Advance(TimeSpan.FromSeconds(10));
        var renewed2 = await batch.RenewLeaseAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(2, renewed2.Count);
        Assert.False(renewed2.ContainsKey(batch.Items[0].Id));
        Assert.True(renewed2.ContainsKey(batch.Items[1].Id));
        Assert.True(renewed2.ContainsKey(batch.Items[2].Id));

        // Advance past original lease so only renewed items are still valid
        time.Advance(TimeSpan.FromSeconds(20));
        await batch.AcknowledgeAsync(1); // completes b, leaves c open in the batch
        Assert.Equal(1, batch.RemainingCount);
        await batch.ReleaseRemainingAsync(); // releases c using updated copy
        Assert.Equal(0, batch.RemainingCount);
        Assert.Equal(1, queue.PendingCount);
        Assert.Single(queue.DeadLetters);
        Assert.Equal("a", queue.DeadLetters[0].Payload);
    }

    [Fact]
    public async Task QueueWorker_fails_fast_when_AutoRenewLease_enabled_on_unsupported_queue()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 8, 0, 0, TimeSpan.Zero));
        var queue = new MinimalUnsupportedQueue();
        var options = new QueueWorkerOptions
        {
            Enabled = true,
            AutoRenewLease = true,
            LeaseDuration = TimeSpan.FromSeconds(30),
            MaxRenewalDuration = TimeSpan.FromMinutes(5),
        };
        using var env = CreateQueueWorkerEnv(time, queue, options, (_, _) => Task.CompletedTask);

        await Assert.ThrowsAsync<InvalidOperationException>(() => env.Worker.StartAsync(CancellationToken.None));
        var result = await env.Worker.RunBatchAsync();
        Assert.Equal(WorkerIterationStatus.Failed, result.Status);
        Assert.IsType<InvalidOperationException>(result.Error);
        Assert.Contains("SupportsLeaseRenewal", result.Error!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task QueueWorker_disabled_AutoRenewLease_does_not_renew()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 8, 0, 0, TimeSpan.Zero));
        var inner = new InMemoryWorkQueue<string>(time, "no-renew");
        var spy = new SpyWorkQueue<string>(inner);
        await inner.EnqueueAsync("item-1");

        var handlerEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseHandler = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var options = new QueueWorkerOptions
        {
            AutoRenewLease = false,
            LeaseDuration = TimeSpan.FromSeconds(30),
        };

        using var env = CreateQueueWorkerEnv(time, spy, options, async (_, _) =>
        {
            handlerEntered.TrySetResult();
            await releaseHandler.Task;
        });

        var runTask = env.Worker.RunBatchAsync();
        await handlerEntered.Task;
        time.Advance(TimeSpan.FromSeconds(20));
        await Task.Yield();
        releaseHandler.TrySetResult();

        var result = await runTask;
        Assert.Equal(WorkerIterationStatus.Succeeded, result.Status);
        Assert.Equal(0, spy.RenewBatchCalls);
        Assert.Equal(0, spy.RenewSingleCalls);
        Assert.Equal(0, inner.PendingCount);
    }

    [Fact]
    public async Task QueueWorker_renews_active_and_waiting_items_every_third_of_LeaseDuration_and_completes_with_updated_copy()
    {
        var time = new SignalingTimeProvider(new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 8, 0, 0, TimeSpan.Zero)));
        var inner = new InMemoryWorkQueue<string>(time, "renew-concurrency");
        var spy = new SpyWorkQueue<string>(inner);
        await inner.EnqueueAsync("item-1");
        await inner.EnqueueAsync("item-2");

        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completed = new ConcurrentQueue<string>();

        var options = new QueueWorkerOptions
        {
            BatchSize = 2,
            MaxConcurrency = 1, // item-2 waits while item-1 runs
            LeaseDuration = TimeSpan.FromSeconds(30), // renew every 10s
            MaxRenewalDuration = TimeSpan.FromMinutes(5),
            AutoRenewLease = true,
        };

        using var env = CreateQueueWorkerEnv(time, spy, options, async (item, _) =>
        {
            if (item.Payload == "item-1")
            {
                firstEntered.TrySetResult();
                await releaseFirst.Task;
            }

            completed.Enqueue(item.Payload);
        });

        var runTask = env.Worker.RunBatchAsync();
        await firstEntered.Task;

        // Advance past original 30s lease in 10s steps (4 renewals -> 40s elapsed)
        for (var i = 1; i <= 4; i++)
        {
            var renewedTcs = spy.WaitNextRenewBatch();
            await time.AdvanceAfterNextTimerAsync(i, TimeSpan.FromSeconds(10));
            var renewedIds = await renewedTcs.WaitAsync(TimeSpan.FromSeconds(5));
            // Both item-1 (running) and item-2 (waiting for MaxConcurrency) are renewed!
            Assert.Equal(2, renewedIds.Count);
        }

        releaseFirst.TrySetResult();
        var result = await runTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(WorkerIterationStatus.Succeeded, result.Status);
        Assert.Equal(["item-1", "item-2"], completed.ToArray());
        Assert.Equal(0, inner.PendingCount);
        Assert.Empty(inner.DeadLetters);
        Assert.True(spy.RenewBatchCalls >= 4);
    }

    [Fact]
    public async Task QueueWorker_lost_lease_cancels_handler_skips_settlement_skips_unstarted_item_and_records_lease_lost()
    {
        var time = new SignalingTimeProvider(new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 8, 0, 0, TimeSpan.Zero)));
        var inner = new InMemoryWorkQueue<string>(time, "lost-lease");
        var spy = new SpyWorkQueue<string>(inner);
        await inner.EnqueueAsync("running");
        await inner.EnqueueAsync("waiting");

        var handlerEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handlerCanceled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var startedPayloads = new ConcurrentQueue<string>();

        var options = new QueueWorkerOptions
        {
            BatchSize = 2,
            MaxConcurrency = 1,
            LeaseDuration = TimeSpan.FromSeconds(30),
            MaxRenewalDuration = TimeSpan.FromMinutes(5),
            AutoRenewLease = true,
        };

        using var env = CreateQueueWorkerEnv(time, spy, options, async (item, ct) =>
        {
            startedPayloads.Enqueue(item.Payload);
            handlerEntered.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }
            catch (OperationCanceledException)
            {
                handlerCanceled.TrySetResult(true);
                throw;
            }
        });

        // Simulate both leases lost on the first renewal
        spy.NextRenewOverride = (_, _, _) =>
            Task.FromResult<IReadOnlyDictionary<string, DateTimeOffset>>(new Dictionary<string, DateTimeOffset>());

        var runTask = env.Worker.RunBatchAsync();
        await handlerEntered.Task;

        await time.AdvanceAfterNextTimerAsync(1, TimeSpan.FromSeconds(10));
        Assert.True(await handlerCanceled.Task.WaitAsync(TimeSpan.FromSeconds(5)));

        var result = await runTask.WaitAsync(TimeSpan.FromSeconds(5));
        // Lost lease is NOT a handler/iteration failure
        Assert.Equal(WorkerIterationStatus.Succeeded, result.Status);
        // Unstarted item was skipped
        Assert.Equal(["running"], startedPayloads.ToArray());
        // Neither item was settled (no Complete, Release, or Fail)
        Assert.Equal(0, spy.CompleteCalls);
        Assert.Equal(0, spy.ReleaseCalls);
        Assert.Equal(0, spy.FailCalls);
        // Telemetry recorded lease_lost for both items
        Assert.Equal(2, env.GetOutcomeCount("lease_lost"));
        Assert.Equal(0, env.GetOutcomeCount("retry"));
        Assert.Equal(0, env.GetOutcomeCount("failed"));
        Assert.Contains(env.Logs, l => l.Level == LogLevel.Warning && l.Message.Contains("Lease lost", StringComparison.Ordinal));
    }

    [Fact]
    public async Task QueueWorker_transient_renewal_error_retries_and_recovers_before_expiry()
    {
        var time = new SignalingTimeProvider(new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 8, 0, 0, TimeSpan.Zero)));
        var inner = new InMemoryWorkQueue<string>(time, "transient-recover");
        var spy = new SpyWorkQueue<string>(inner);
        await inner.EnqueueAsync("item-1");

        var handlerEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseHandler = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var failCount = 0;
        spy.NextRenewOverride = (items, lease, ct) =>
        {
            if (Interlocked.Increment(ref failCount) <= 2)
            {
                throw new InvalidOperationException("transient-db-blip");
            }

            return inner.RenewLeaseBatchAsync(items, lease, ct);
        };

        var options = new QueueWorkerOptions
        {
            LeaseDuration = TimeSpan.FromSeconds(30),
            MaxRenewalDuration = TimeSpan.FromMinutes(5),
            AutoRenewLease = true,
        };

        using var env = CreateQueueWorkerEnv(time, spy, options, async (_, ct) =>
        {
            handlerEntered.TrySetResult();
            await releaseHandler.Task.WaitAsync(ct);
        });

        var runTask = env.Worker.RunBatchAsync();
        await handlerEntered.Task;

        // First renewal at 10s fails transiently -> retry at +1s (11s) fails -> retry at +2s (13s) succeeds!
        var firstAttempt = spy.WaitNextRenewBatch();
        await time.AdvanceAfterNextTimerAsync(1, TimeSpan.FromSeconds(10));
        await firstAttempt.WaitAsync(TimeSpan.FromSeconds(5));

        var secondAttempt = spy.WaitNextRenewBatch();
        await time.AdvanceAfterNextTimerAsync(2, TimeSpan.FromSeconds(1));
        await secondAttempt.WaitAsync(TimeSpan.FromSeconds(5));

        var thirdAttempt = spy.WaitNextRenewBatch();
        await time.AdvanceAfterNextTimerAsync(3, TimeSpan.FromSeconds(2));
        var renewed = await thirdAttempt.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(renewed);

        // Advance past original 30s lease (now at 33s; renewed lease valid until 43s)
        time.Advance(TimeSpan.FromSeconds(20));
        releaseHandler.TrySetResult();

        var result = await runTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(WorkerIterationStatus.Succeeded, result.Status);
        Assert.Equal(0, inner.PendingCount);
        Assert.Equal(1, env.GetOutcomeCount("done"));
        Assert.Equal(0, env.GetOutcomeCount("lease_lost"));
    }

    [Fact]
    public async Task QueueWorker_transient_renewal_errors_past_known_lease_end_treat_item_as_lost()
    {
        var time = new SignalingTimeProvider(new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 8, 0, 0, TimeSpan.Zero)));
        var inner = new InMemoryWorkQueue<string>(time, "transient-expire");
        var spy = new SpyWorkQueue<string>(inner);
        await inner.EnqueueAsync("item-1");

        var handlerEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handlerCanceled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        spy.NextRenewOverride = (_, _, _) => throw new InvalidOperationException("db-down");

        var options = new QueueWorkerOptions
        {
            LeaseDuration = TimeSpan.FromSeconds(30),
            MaxRenewalDuration = TimeSpan.FromMinutes(5),
            AutoRenewLease = true,
        };

        using var env = CreateQueueWorkerEnv(time, spy, options, async (_, ct) =>
        {
            handlerEntered.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }
            catch (OperationCanceledException)
            {
                handlerCanceled.TrySetResult(true);
                throw;
            }
        });

        var runTask = env.Worker.RunBatchAsync();
        await handlerEntered.Task;

        // Step time forward past the 30s known lease end
        var steps = new[] { 10, 1, 2, 4, 8, 5 }; // total = 30s
        for (var i = 0; i < steps.Length; i++)
        {
            if (handlerCanceled.Task.IsCompleted)
            {
                break;
            }

            var attempt = spy.WaitNextRenewBatch();
            await time.AdvanceAfterNextTimerAsync(i + 1, TimeSpan.FromSeconds(steps[i]));
            await attempt.WaitAsync(TimeSpan.FromSeconds(5));
        }

        Assert.True(await handlerCanceled.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        var result = await runTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(WorkerIterationStatus.Succeeded, result.Status);
        Assert.Equal(0, spy.CompleteCalls);
        Assert.Equal(0, spy.ReleaseCalls);
        Assert.Equal(0, spy.FailCalls);
        Assert.Equal(1, env.GetOutcomeCount("lease_lost"));
    }

    [Fact]
    public async Task QueueWorker_MaxRenewalDuration_cap_cancels_handler_and_settles_as_normal_failure_with_valid_lease()
    {
        var time = new SignalingTimeProvider(new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 8, 0, 0, TimeSpan.Zero)));
        var inner = new InMemoryWorkQueue<string>(time, "cap-test");
        var spy = new SpyWorkQueue<string>(inner);
        await inner.EnqueueAsync("stuck-retry");
        await inner.EnqueueAsync("unstarted-waiting");

        var handlerEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var options = new QueueWorkerOptions
        {
            BatchSize = 2,
            MaxConcurrency = 1,
            LeaseDuration = TimeSpan.FromSeconds(30),     // renew every 10s
            MaxRenewalDuration = TimeSpan.FromSeconds(45), // cap at 45s while lease lasts until 70s!
            MaxAttempts = 2,
            RetryDelay = TimeSpan.FromSeconds(5),
            AutoRenewLease = true,
        };

        using var env = CreateQueueWorkerEnv(time, spy, options, async (_, ct) =>
        {
            handlerEntered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        });

        var runTask = env.Worker.RunBatchAsync();
        await handlerEntered.Task;

        // Renew at 10, 20, 30, 40s
        for (var i = 1; i <= 4; i++)
        {
            var renewed = spy.WaitNextRenewBatch();
            await time.AdvanceAfterNextTimerAsync(i, TimeSpan.FromSeconds(10));
            await renewed.WaitAsync(TimeSpan.FromSeconds(5));
        }

        // Advance 5s to reach MaxRenewalDuration = 45s
        await time.AdvanceAfterNextTimerAsync(5, TimeSpan.FromSeconds(5));
        var result = await runTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(WorkerIterationStatus.Succeeded, result.Status);
        // Attempt 1 < MaxAttempts 2 -> released for retry; unstarted item released with no delay
        Assert.Equal(1, env.GetOutcomeCount("retry"));
        Assert.Equal(0, env.GetOutcomeCount("failed"));
        Assert.Equal(2, inner.PendingCount);
        Assert.Empty(inner.DeadLetters);

        // Now run with MaxAttempts = 1 so cap immediately quarantines
        var inner2 = new InMemoryWorkQueue<string>(time, "cap-quarantine");
        await inner2.EnqueueAsync("stuck-quarantine");
        var spy2 = new SpyWorkQueue<string>(inner2);
        var entered2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        options.MaxAttempts = 1;
        options.BatchSize = 1;

        using var env2 = CreateQueueWorkerEnv(time, spy2, options, async (_, ct) =>
        {
            entered2.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        });

        var baseTimerCount = time.TimerCount;
        var runTask2 = env2.Worker.RunBatchAsync();
        await entered2.Task;
        for (var i = 1; i <= 4; i++)
        {
            var renewed = spy2.WaitNextRenewBatch();
            await time.AdvanceAfterNextTimerAsync(baseTimerCount + i, TimeSpan.FromSeconds(10));
            await renewed.WaitAsync(TimeSpan.FromSeconds(5));
        }

        await time.AdvanceAfterNextTimerAsync(baseTimerCount + 5, TimeSpan.FromSeconds(5));
        await runTask2.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, env2.GetOutcomeCount("failed"));
        Assert.Single(inner2.DeadLetters);
        Assert.Equal("stuck-quarantine", inner2.DeadLetters[0].Payload);
    }

    [Fact]
    public async Task Heartbeat_stays_alive_during_renewal_without_clearing_prior_consecutive_failures()
    {
        var time = new SignalingTimeProvider(new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 8, 0, 0, TimeSpan.Zero)));
        var healthOptions = new StaticOptionsMonitor<HealthOptions>(new HealthOptions
        {
            HeartbeatGracePadding = TimeSpan.FromSeconds(30),
            HeartbeatStaleMultiplier = 2,
        });
        var registry = new WorkerHeartbeatRegistry(healthOptions, time);
        var healthCheck = new WorkerHeartbeatHealthCheck(registry, time);

        var inner = new InMemoryWorkQueue<string>(time, "hb-keepalive");
        var spy = new SpyWorkQueue<string>(inner);
        await inner.EnqueueAsync("long-job");

        var handlerEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseHandler = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var options = new QueueWorkerOptions
        {
            LeaseDuration = TimeSpan.FromSeconds(30), // renew every 10s
            MaxRenewalDuration = TimeSpan.FromMinutes(10),
            MinIdleDelay = TimeSpan.FromSeconds(5),
            MaxIdleDelay = TimeSpan.FromSeconds(30),
            AutoRenewLease = true,
        };

        using var env = CreateQueueWorkerEnv(time, spy, options, async (_, _) =>
        {
            handlerEntered.TrySetResult();
            await releaseHandler.Task;
        }, heartbeat: registry);

        var runTask = env.Worker.RunBatchAsync();
        await handlerEntered.Task;

        // Record a prior failure on the now-registered worker (simulating an earlier failed iteration)
        registry.Failure("test-queue", new InvalidOperationException("prior-error"));

        // Advance 2 full minutes (well past the 1-minute grace!) renewing every 10s
        for (var i = 1; i <= 12; i++)
        {
            var renewed = spy.WaitNextRenewBatch();
            await time.AdvanceAfterNextTimerAsync(i, TimeSpan.FromSeconds(10));
            await renewed.WaitAsync(TimeSpan.FromSeconds(5));
        }

        // Health check must be Degraded (NOT Unhealthy, and NOT Healthy because ConsecutiveFailures == 1 was preserved!)
        var midHealth = await healthCheck.CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(HealthStatus.Degraded, midHealth.Status);
        var snap = Assert.Single(registry.Snapshot());
        Assert.Equal(1, snap.ConsecutiveFailures);
        Assert.Equal("prior-error", snap.LastError);
        Assert.Null(snap.LastSuccess);

        releaseHandler.TrySetResult();
        await runTask.WaitAsync(TimeSpan.FromSeconds(5));

        // After iteration succeeds, ConsecutiveFailures clears -> Healthy
        var afterSuccess = await healthCheck.CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(HealthStatus.Healthy, afterSuccess.Status);

        // If no further activity happens past grace, it becomes Unhealthy
        time.Advance(TimeSpan.FromMinutes(2));
        var stale = await healthCheck.CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(HealthStatus.Unhealthy, stale.Status);
    }

    [Fact]
    public async Task BatchQueueWorker_renews_unsettled_remainder_and_stops_renewing_acknowledged_prefix()
    {
        var time = new SignalingTimeProvider(new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 8, 0, 0, TimeSpan.Zero)));
        var inner = new InMemoryWorkQueue<string>(time, "batch-renew");
        var spy = new SpyWorkQueue<string>(inner);
        await inner.EnqueueAsync("item-1");
        await inner.EnqueueAsync("item-2");
        await inner.EnqueueAsync("item-3");

        var phase1Entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var proceedToAck = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ackedPrefix = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishBatch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var options = new QueueWorkerOptions
        {
            BatchSize = 3,
            LeaseDuration = TimeSpan.FromSeconds(30), // renew every 10s
            MaxRenewalDuration = TimeSpan.FromMinutes(5),
            AutoRenewLease = true,
        };

        using var env = CreateBatchWorkerEnv(time, spy, options, async (batch, ct) =>
        {
            phase1Entered.TrySetResult();
            await proceedToAck.Task.WaitAsync(ct);

            // Acknowledge prefix of 2 items; item-3 stays open
            await batch.AcknowledgeAsync(2, ct);
            ackedPrefix.TrySetResult();

            await finishBatch.Task.WaitAsync(ct);
            // Return normally -> completes item-3 with its renewed WorkItem copy
        });

        var runTask = env.Worker.RunBatchAsync();
        await phase1Entered.Task;

        // First renewal at 10s renews all 3 items
        var renew1 = spy.WaitNextRenewBatch();
        await time.AdvanceAfterNextTimerAsync(1, TimeSpan.FromSeconds(10));
        var ids1 = await renew1.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(3, ids1.Count);

        proceedToAck.TrySetResult();
        await ackedPrefix.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Subsequent renewals (20s, 30s, 40s) renew ONLY item-3!
        for (var i = 2; i <= 4; i++)
        {
            var renewNext = spy.WaitNextRenewBatch();
            await time.AdvanceAfterNextTimerAsync(i, TimeSpan.FromSeconds(10));
            var idsNext = await renewNext.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Single(idsNext);
        }

        finishBatch.TrySetResult();
        var result = await runTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(WorkerIterationStatus.Succeeded, result.Status);
        Assert.Equal(3, result.ItemCount);
        Assert.Equal(0, inner.PendingCount);
    }

    [Fact]
    public async Task BatchQueueWorker_lost_lease_cancels_batch_does_not_settle_lost_item_and_releases_still_held_items()
    {
        var time = new SignalingTimeProvider(new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 8, 0, 0, TimeSpan.Zero)));
        var inner = new InMemoryWorkQueue<string>(time, "batch-lost");
        var spy = new SpyWorkQueue<string>(inner);
        await inner.EnqueueAsync("item-1");
        await inner.EnqueueAsync("item-2");

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        // Simulate item-1 renewed, item-2 lost!
        spy.NextRenewOverride = async (items, lease, ct) =>
        {
            var first = items[0];
            var until = await inner.RenewLeaseAsync(first, lease, ct);
            var dict = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
            if (until is { } u)
            {
                dict[first.Id] = u;
            }

            return dict;
        };

        var options = new QueueWorkerOptions
        {
            BatchSize = 2,
            LeaseDuration = TimeSpan.FromSeconds(30),
            MaxRenewalDuration = TimeSpan.FromMinutes(5),
            AutoRenewLease = true,
        };

        using var env = CreateBatchWorkerEnv(time, spy, options, async (_, ct) =>
        {
            entered.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }
            catch (OperationCanceledException)
            {
                canceled.TrySetResult(true);
                throw;
            }
        });

        var runTask = env.Worker.RunBatchAsync();
        await entered.Task;
        await time.AdvanceAfterNextTimerAsync(1, TimeSpan.FromSeconds(10));

        Assert.True(await canceled.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        var result = await runTask.WaitAsync(TimeSpan.FromSeconds(5));

        // Not treated as failure
        Assert.Equal(WorkerIterationStatus.Succeeded, result.Status);
        // Lost item-2 was NOT settled; still-held item-1 WAS released back to queue
        Assert.Equal(1, env.GetOutcomeCount("lease_lost"));
        Assert.Equal(1, inner.PendingCount);
        var reclaimed = await inner.ClaimAsync(10, TimeSpan.FromSeconds(30), CancellationToken.None);
        var only = Assert.Single(reclaimed);
        Assert.Equal("item-1", only.Payload);
    }

    [Fact]
    public async Task BatchQueueWorker_MaxRenewalDuration_cap_cancels_batch_and_retries_or_quarantines_remaining()
    {
        var time = new SignalingTimeProvider(new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 8, 0, 0, TimeSpan.Zero)));
        var inner = new InMemoryWorkQueue<string>(time, "batch-cap");
        var spy = new SpyWorkQueue<string>(inner);
        await inner.EnqueueAsync("item-1");

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var options = new QueueWorkerOptions
        {
            BatchSize = 1,
            LeaseDuration = TimeSpan.FromSeconds(30),
            MaxRenewalDuration = TimeSpan.FromSeconds(45),
            MaxAttempts = 1,
            AutoRenewLease = true,
        };

        using var env = CreateBatchWorkerEnv(time, spy, options, async (_, ct) =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        });

        var runTask = env.Worker.RunBatchAsync();
        await entered.Task;
        for (var i = 1; i <= 4; i++)
        {
            var r = spy.WaitNextRenewBatch();
            await time.AdvanceAfterNextTimerAsync(i, TimeSpan.FromSeconds(10));
            await r.WaitAsync(TimeSpan.FromSeconds(5));
        }

        await time.AdvanceAfterNextTimerAsync(5, TimeSpan.FromSeconds(5));
        var result = await runTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(WorkerIterationStatus.Failed, result.Status);
        Assert.IsType<TimeoutException>(result.Error);
        Assert.Single(inner.DeadLetters);
        Assert.Equal("item-1", inner.DeadLetters[0].Payload);
    }

    [Fact]
    public async Task BatchQueueWorker_fails_fast_on_unsupported_IWorkQueue_and_warns_once_on_IBatchMessageQueue()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 8, 0, 0, TimeSpan.Zero));
        var options = new QueueWorkerOptions
        {
            Enabled = true,
            AutoRenewLease = true,
            LeaseDuration = TimeSpan.FromSeconds(30),
            MaxRenewalDuration = TimeSpan.FromMinutes(5),
        };

        // Unsupported IWorkQueue<T> fails fast
        using var unsupportedEnv = CreateBatchWorkerEnv(time, new MinimalUnsupportedQueue(), options, (_, _) => Task.CompletedTask);
        await Assert.ThrowsAsync<InvalidOperationException>(() => unsupportedEnv.Worker.StartAsync(CancellationToken.None));
        var failResult = await unsupportedEnv.Worker.RunBatchAsync();
        Assert.Equal(WorkerIterationStatus.Failed, failResult.Status);
        Assert.IsType<InvalidOperationException>(failResult.Error);

        // IBatchMessageQueue<T> warns once and continues without breaking shared config
        var bmq = new BoundedMemoryQueue<string>("bmq-warn");
        await bmq.EnqueueAsync("m1");
        await bmq.EnqueueAsync("m2");
        using var bmqEnv = CreateBoundedBatchWorkerEnv(time, bmq, options, (_, _) => Task.CompletedTask);
        var r1 = await bmqEnv.Worker.RunBatchAsync();
        var r2 = await bmqEnv.Worker.RunBatchAsync();
        Assert.Equal(WorkerIterationStatus.Succeeded, r1.Status);
        Assert.Equal(WorkerIterationStatus.Succeeded, r2.Status);
        Assert.Equal(2, bmq.CompletedCount);
        var warnings = bmqEnv.Logs.Where(l => l.Level == LogLevel.Warning && l.Message.Contains("IBatchMessageQueue", StringComparison.Ordinal)).ToArray();
        Assert.Single(warnings);
    }

    private static QueueWorkerEnv CreateQueueWorkerEnv(
        TimeProvider time,
        IWorkQueue<string> queue,
        QueueWorkerOptions options,
        Func<WorkItem<string>, CancellationToken, Task> handle,
        IWorkerHeartbeat? heartbeat = null)
    {
        var logs = new ConcurrentQueue<(LogLevel Level, string Message)>();
        var loggerFactory = new RecordingLoggerFactory(logs);
        var services = new ServiceCollection();
        services.AddScoped<IWorkItemHandler<string>>(_ => new DelegateHandler(handle));
        var provider = services.BuildServiceProvider();

        var hb = heartbeat ?? new WorkerHeartbeatRegistry(new StaticOptionsMonitor<HealthOptions>(new HealthOptions()), time);
        var meterFactory = new SimpleMeterFactory();
        var telemetry = new WorkerTelemetry(meterFactory, hb);
        var outcomes = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);
        var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Name == "worker.items.processed")
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, measurement, tags, _) =>
        {
            foreach (var tag in tags)
            {
                if (tag.Key == "outcome" && tag.Value is string outcome)
                {
                    outcomes.AddOrUpdate(outcome, measurement, (_, cur) => cur + measurement);
                }
            }
        });
        listener.Start();

        var context = new WorkerContext(
            provider.GetRequiredService<IServiceScopeFactory>(),
            hb,
            new NoOpWorkerIterationObserver(),
            loggerFactory,
            telemetry,
            time);
        var worker = new TestQueueWorker(context, queue, new StaticOptionsMonitor<QueueWorkerOptions>(options));
        return new QueueWorkerEnv(worker, provider, listener, meterFactory, logs, outcomes);
    }

    private static BatchWorkerEnv CreateBatchWorkerEnv(
        TimeProvider time,
        IWorkQueue<string> queue,
        QueueWorkerOptions options,
        Func<QueueBatchContext<string>, CancellationToken, Task> process)
    {
        var logs = new ConcurrentQueue<(LogLevel Level, string Message)>();
        var loggerFactory = new RecordingLoggerFactory(logs);
        var provider = new ServiceCollection().BuildServiceProvider();
        var hb = new WorkerHeartbeatRegistry(new StaticOptionsMonitor<HealthOptions>(new HealthOptions()), time);
        var meterFactory = new SimpleMeterFactory();
        var telemetry = new WorkerTelemetry(meterFactory, hb);
        var outcomes = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);
        var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Name == "worker.items.processed")
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, measurement, tags, _) =>
        {
            foreach (var tag in tags)
            {
                if (tag.Key == "outcome" && tag.Value is string outcome)
                {
                    outcomes.AddOrUpdate(outcome, measurement, (_, cur) => cur + measurement);
                }
            }
        });
        listener.Start();

        var context = new WorkerContext(
            provider.GetRequiredService<IServiceScopeFactory>(),
            hb,
            new NoOpWorkerIterationObserver(),
            loggerFactory,
            telemetry,
            time);
        var worker = new TestWorkBatchWorker(context, queue, new StaticOptionsMonitor<QueueWorkerOptions>(options), process);
        return new BatchWorkerEnv(worker, provider, listener, meterFactory, logs, outcomes);
    }

    private static BatchWorkerEnv CreateBoundedBatchWorkerEnv(
        TimeProvider time,
        IBatchMessageQueue<string> queue,
        QueueWorkerOptions options,
        Func<QueueBatchContext<string>, CancellationToken, Task> process)
    {
        var logs = new ConcurrentQueue<(LogLevel Level, string Message)>();
        var loggerFactory = new RecordingLoggerFactory(logs);
        var provider = new ServiceCollection().BuildServiceProvider();
        var hb = new WorkerHeartbeatRegistry(new StaticOptionsMonitor<HealthOptions>(new HealthOptions()), time);
        var meterFactory = new SimpleMeterFactory();
        var telemetry = new WorkerTelemetry(meterFactory, hb);
        var outcomes = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);
        var listener = new MeterListener();
        listener.Start();

        var context = new WorkerContext(
            provider.GetRequiredService<IServiceScopeFactory>(),
            hb,
            new NoOpWorkerIterationObserver(),
            loggerFactory,
            telemetry,
            time);
        var worker = new TestBoundedBatchWorker(context, queue, new StaticOptionsMonitor<QueueWorkerOptions>(options), process);
        return new BatchWorkerEnv(worker, provider, listener, meterFactory, logs, outcomes);
    }

    private sealed class QueueWorkerEnv(
        TestQueueWorker worker,
        ServiceProvider provider,
        MeterListener listener,
        SimpleMeterFactory meterFactory,
        ConcurrentQueue<(LogLevel Level, string Message)> logs,
        ConcurrentDictionary<string, long> outcomes) : IDisposable
    {
        public TestQueueWorker Worker { get; } = worker;
        public ConcurrentQueue<(LogLevel Level, string Message)> Logs { get; } = logs;
        public long GetOutcomeCount(string outcome) => outcomes.GetValueOrDefault(outcome);
        public void Dispose()
        {
            listener.Dispose();
            meterFactory.Dispose();
            Worker.Dispose();
            provider.Dispose();
        }
    }

    private sealed class BatchWorkerEnv(
        BatchQueueWorker<string> worker,
        ServiceProvider provider,
        MeterListener listener,
        SimpleMeterFactory meterFactory,
        ConcurrentQueue<(LogLevel Level, string Message)> logs,
        ConcurrentDictionary<string, long> outcomes) : IDisposable
    {
        public BatchQueueWorker<string> Worker { get; } = worker;
        public ConcurrentQueue<(LogLevel Level, string Message)> Logs { get; } = logs;
        public long GetOutcomeCount(string outcome) => outcomes.GetValueOrDefault(outcome);
        public void Dispose()
        {
            listener.Dispose();
            meterFactory.Dispose();
            Worker.Dispose();
            provider.Dispose();
        }
    }

    private sealed class TestQueueWorker(
        WorkerContext context,
        IWorkQueue<string> queue,
        IOptionsMonitor<QueueWorkerOptions> options) : QueueWorker<string>(context, queue, options)
    {
        protected override string WorkerName => "test-queue";
    }

    private sealed class TestWorkBatchWorker(
        WorkerContext context,
        IWorkQueue<string> queue,
        IOptionsMonitor<QueueWorkerOptions> options,
        Func<QueueBatchContext<string>, CancellationToken, Task> process) : BatchQueueWorker<string>(context, queue, options)
    {
        protected override string WorkerName => "test-batch";
        protected override Task ProcessBatchAsync(QueueBatchContext<string> batch, CancellationToken cancellationToken) =>
            process(batch, cancellationToken);
    }

    private sealed class TestBoundedBatchWorker(
        WorkerContext context,
        IBatchMessageQueue<string> queue,
        IOptionsMonitor<QueueWorkerOptions> options,
        Func<QueueBatchContext<string>, CancellationToken, Task> process) : BatchQueueWorker<string>(context, queue, options)
    {
        protected override string WorkerName => "test-bounded-batch";
        protected override Task ProcessBatchAsync(QueueBatchContext<string> batch, CancellationToken cancellationToken) =>
            process(batch, cancellationToken);
    }

    private sealed class DelegateHandler(Func<WorkItem<string>, CancellationToken, Task> handle) : IWorkItemHandler<string>
    {
        public Task HandleAsync(WorkItem<string> item, CancellationToken cancellationToken) => handle(item, cancellationToken);
    }

    private sealed class SpyWorkQueue<T>(IWorkQueue<T> inner) : IWorkQueue<T>
    {
        private readonly object _gate = new();
        private TaskCompletionSource<IReadOnlyList<string>>? _nextRenew;
        private int _renewBatchCalls;
        private int _renewSingleCalls;
        private int _completeCalls;
        private int _releaseCalls;
        private int _failCalls;

        public int RenewBatchCalls => Volatile.Read(ref _renewBatchCalls);
        public int RenewSingleCalls => Volatile.Read(ref _renewSingleCalls);
        public int CompleteCalls => Volatile.Read(ref _completeCalls);
        public int ReleaseCalls => Volatile.Read(ref _releaseCalls);
        public int FailCalls => Volatile.Read(ref _failCalls);

        public Func<IReadOnlyList<WorkItem<T>>, TimeSpan, CancellationToken, Task<IReadOnlyDictionary<string, DateTimeOffset>>>? NextRenewOverride { get; set; }

        public Task<IReadOnlyList<string>> WaitNextRenewBatch()
        {
            lock (_gate)
            {
                _nextRenew = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
                return _nextRenew.Task;
            }
        }

        public bool SupportsLeaseRenewal => inner.SupportsLeaseRenewal;

        public Task<IReadOnlyList<WorkItem<T>>> ClaimAsync(int max, TimeSpan leaseDuration, CancellationToken cancellationToken) =>
            inner.ClaimAsync(max, leaseDuration, cancellationToken);

        public Task CompleteAsync(WorkItem<T> item, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _completeCalls);
            return inner.CompleteAsync(item, cancellationToken);
        }

        public Task CompleteBatchAsync(IReadOnlyList<WorkItem<T>> items, CancellationToken cancellationToken)
        {
            Interlocked.Add(ref _completeCalls, items.Count);
            return inner.CompleteBatchAsync(items, cancellationToken);
        }

        public Task ReleaseAsync(WorkItem<T> item, TimeSpan? delay, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _releaseCalls);
            return inner.ReleaseAsync(item, delay, cancellationToken);
        }

        public Task ReleaseBatchAsync(IReadOnlyList<WorkItem<T>> items, TimeSpan? delay, CancellationToken cancellationToken)
        {
            Interlocked.Add(ref _releaseCalls, items.Count);
            return inner.ReleaseBatchAsync(items, delay, cancellationToken);
        }

        public Task FailAsync(WorkItem<T> item, string reason, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _failCalls);
            return inner.FailAsync(item, reason, cancellationToken);
        }

        public Task<long?> GetPendingCountAsync(CancellationToken cancellationToken) =>
            inner.GetPendingCountAsync(cancellationToken);

        public Task<DateTimeOffset?> RenewLeaseAsync(WorkItem<T> item, TimeSpan leaseDuration, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _renewSingleCalls);
            return inner.RenewLeaseAsync(item, leaseDuration, cancellationToken);
        }

        public async Task<IReadOnlyDictionary<string, DateTimeOffset>> RenewLeaseBatchAsync(
            IReadOnlyList<WorkItem<T>> items,
            TimeSpan leaseDuration,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _renewBatchCalls);
            var ids = items.Select(i => i.Id).ToArray();
            try
            {
                if (NextRenewOverride is { } handler)
                {
                    return await handler(items, leaseDuration, cancellationToken).ConfigureAwait(false);
                }

                return await inner.RenewLeaseBatchAsync(items, leaseDuration, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                TaskCompletionSource<IReadOnlyList<string>>? waiter;
                lock (_gate)
                {
                    waiter = _nextRenew;
                    _nextRenew = null;
                }

                waiter?.TrySetResult(ids);
            }
        }
    }

    private sealed class MinimalUnsupportedQueue : IWorkQueue<string>
    {
        public Task<IReadOnlyList<WorkItem<string>>> ClaimAsync(int max, TimeSpan leaseDuration, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<WorkItem<string>>>([]);
        public Task CompleteAsync(WorkItem<string> item, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task ReleaseAsync(WorkItem<string> item, TimeSpan? delay, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task FailAsync(WorkItem<string> item, string reason, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class SingleRenewOnlyQueue(string allowedId) : IWorkQueue<string>
    {
        public bool SupportsLeaseRenewal => true;
        public Task<IReadOnlyList<WorkItem<string>>> ClaimAsync(int max, TimeSpan leaseDuration, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<WorkItem<string>>>([]);
        public Task CompleteAsync(WorkItem<string> item, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task ReleaseAsync(WorkItem<string> item, TimeSpan? delay, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task FailAsync(WorkItem<string> item, string reason, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<DateTimeOffset?> RenewLeaseAsync(WorkItem<string> item, TimeSpan leaseDuration, CancellationToken cancellationToken) =>
            Task.FromResult<DateTimeOffset?>(item.Id == allowedId ? DateTimeOffset.UtcNow + leaseDuration : null);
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

    private sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    private sealed class SimpleMeterFactory : IMeterFactory
    {
        private readonly List<Meter> _meters = [];
        public Meter Create(MeterOptions options)
        {
            var meter = new Meter(options);
            _meters.Add(meter);
            return meter;
        }

        public void Dispose()
        {
            foreach (var m in _meters)
            {
                m.Dispose();
            }
        }
    }

    private sealed class RecordingLoggerFactory(ConcurrentQueue<(LogLevel Level, string Message)> logs) : ILoggerFactory
    {
        public void AddProvider(ILoggerProvider provider) { }
        public ILogger CreateLogger(string categoryName) => new RecordingLogger(logs);
        public void Dispose() { }

        private sealed class RecordingLogger(ConcurrentQueue<(LogLevel Level, string Message)> logs) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                logs.Enqueue((logLevel, formatter(state, exception)));
        }
    }
}
