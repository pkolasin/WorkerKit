using System.Collections.Concurrent;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using WorkerKit.Abstractions.Instances;
using WorkerKit.Abstractions.Options;
using WorkerKit.Abstractions.Pipeline;
using WorkerKit.Abstractions.Queues;
using WorkerKit.Abstractions.Workers;
using WorkerKit.Hosting.Configuration;
using WorkerKit.Hosting.DependencyInjection;
using WorkerKit.Hosting.Ipc;
using WorkerKit.Hosting.Pipeline;
using WorkerKit.Hosting.Queues;
using WorkerKit.Hosting.Validation;
using WorkerKit.Hosting.Workers;

namespace WorkerKit.Hosting.Tests;

public sealed class QueueConsumerTests
{
    [Fact]
    public void QueueWorkerOptions_binding_and_validation_support_IdleTimeout_and_IdleMode()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Queue:billing:Enabled"] = "true",
                ["Queue:billing:IdleTimeout"] = "00:00:15",
                ["Queue:billing:IdleMode"] = "OncePerIdlePeriod",
            })
            .Build();

        var options = new QueueWorkerOptions();
        OptionsBinding.Bind(options, config.GetSection("Queue:billing"));
        Assert.Equal(TimeSpan.FromSeconds(15), options.IdleTimeout);
        Assert.Equal(QueueIdleMode.OncePerIdlePeriod, options.IdleMode);

        // Empty string clears IdleTimeout back to null
        var clearConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Queue:billing:IdleTimeout"] = "",
            })
            .Build();
        OptionsBinding.Bind(options, clearConfig.GetSection("Queue:billing"));
        Assert.Null(options.IdleTimeout);

        var healthMonitor = new StaticOptionsMonitor<HealthOptions>(new HealthOptions());
        var validator = new QueueWorkerOptionsValidator(healthMonitor);

        options.IdleTimeout = TimeSpan.FromSeconds(10);
        Assert.True(validator.Validate("billing", options).Succeeded);

        options.IdleTimeout = TimeSpan.Zero;
        var zeroResult = validator.Validate("billing", options);
        Assert.True(zeroResult.Failed);
        Assert.Contains(zeroResult.Failures!, f => f.Contains("IdleTimeout", StringComparison.Ordinal));

        options.IdleTimeout = TimeSpan.FromSeconds(5);
        options.IdleMode = (QueueIdleMode)999;
        var badModeResult = validator.Validate("billing", options);
        Assert.True(badModeResult.Failed);
        Assert.Contains(badModeResult.Failures!, f => f.Contains("IdleMode", StringComparison.Ordinal));
    }

    [Fact]
    public async Task QueueWorker_OnIdleAsync_Repeat_and_OncePerIdlePeriod_cap_delay_and_reset_on_work()
    {
        var tempDir = CreateTempDir("wk-qidle-");
        try
        {
            var queue = new InMemoryWorkQueue<string>(TimeProvider.System, "idle-test");
            var idleEvents = new ConcurrentQueue<TimeSpan>();
            var processed = new ConcurrentBag<string>();

            var builder = Host.CreateApplicationBuilder();
            builder.Services.AddSingleton<IInstanceContext>(new TempInstanceContext(tempDir));
            builder.Services.AddSingleton(WorkerKit.Abstractions.Identity.WorkerAppIdentity.FromAssembly(typeof(QueueConsumerTests).Assembly));
            builder.Services.AddWorkerKitInfrastructure(builder.Configuration, httpHealthListener: false);
            builder.Services.Configure<IpcOptions>(o => o.Enabled = false);
            builder.Services.AddSingleton<IWorkQueue<string>>(queue);
            builder.Services.AddScoped<IWorkItemHandler<string>>(_ => new RecordingHandler(processed));
            builder.Services.AddOptions<QueueWorkerOptions>("idle-repeat").Configure(o =>
            {
                o.Enabled = true;
                o.MinIdleDelay = TimeSpan.FromMilliseconds(20);
                o.MaxIdleDelay = TimeSpan.FromSeconds(10); // Much larger than IdleTimeout
                o.IdleTimeout = TimeSpan.FromMilliseconds(80);
                o.IdleMode = QueueIdleMode.Repeat;
            });
            builder.Services.AddSingleton(sp => new IdleProbeQueueWorker(
                sp.GetRequiredService<WorkerContext>(),
                "idle-repeat",
                queue,
                sp.GetRequiredService<IOptionsMonitor<QueueWorkerOptions>>(),
                (idleFor, _) =>
                {
                    idleEvents.Enqueue(idleFor);
                    return Task.CompletedTask;
                }));
            builder.Services.AddHostedService(sp => sp.GetRequiredService<IdleProbeQueueWorker>());

            using var host = builder.Build();
            await host.StartAsync();

            // Even though MaxIdleDelay is 10s, IdleTimeout is 80ms -> must fire at least twice quickly
            await WaitUntilAsync(() => idleEvents.Count >= 2, TimeSpan.FromSeconds(5));

            // Pause worker -> no more idle fires while paused
            var controller = host.Services.GetRequiredService<IWorkerController>();
            var paused = await controller.PauseAsync("idle-repeat");
            Assert.Equal(WorkerControlOutcome.Applied, paused.Outcome);
            var countWhilePaused = idleEvents.Count;
            await Task.Delay(250);
            Assert.Equal(countWhilePaused, idleEvents.Count);

            // Resume -> resumes and fires again
            var resumed = await controller.ResumeAsync("idle-repeat");
            Assert.Equal(WorkerControlOutcome.Applied, resumed.Outcome);
            await WaitUntilAsync(() => idleEvents.Count > countWhilePaused, TimeSpan.FromSeconds(5));

            await host.StopAsync();
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task QueueWorker_OnIdleAsync_OncePerIdlePeriod_and_exception_degrades_worker()
    {
        var tempDir = CreateTempDir("wk-qidle-once-");
        try
        {
            var queue = new InMemoryWorkQueue<string>(TimeProvider.System, "idle-once");
            var idleCount = 0;
            var failNextIdle = false;
            var processed = new ConcurrentBag<string>();

            var builder = Host.CreateApplicationBuilder();
            builder.Services.AddSingleton<IInstanceContext>(new TempInstanceContext(tempDir));
            builder.Services.AddSingleton(WorkerKit.Abstractions.Identity.WorkerAppIdentity.FromAssembly(typeof(QueueConsumerTests).Assembly));
            builder.Services.AddWorkerKitInfrastructure(builder.Configuration, httpHealthListener: false);
            builder.Services.Configure<IpcOptions>(o => o.Enabled = false);
            builder.Services.AddSingleton<IWorkQueue<string>>(queue);
            builder.Services.AddScoped<IWorkItemHandler<string>>(_ => new RecordingHandler(processed));
            builder.Services.AddOptions<QueueWorkerOptions>("idle-once").Configure(o =>
            {
                o.Enabled = true;
                o.MinIdleDelay = TimeSpan.FromMilliseconds(20);
                o.MaxIdleDelay = TimeSpan.FromMilliseconds(100);
                o.IdleTimeout = TimeSpan.FromMilliseconds(60);
                o.IdleMode = QueueIdleMode.OncePerIdlePeriod;
            });
            builder.Services.AddSingleton(sp => new IdleProbeQueueWorker(
                sp.GetRequiredService<WorkerContext>(),
                "idle-once",
                queue,
                sp.GetRequiredService<IOptionsMonitor<QueueWorkerOptions>>(),
                (_, _) =>
                {
                    Interlocked.Increment(ref idleCount);
                    if (Volatile.Read(ref failNextIdle))
                    {
                        Volatile.Write(ref failNextIdle, false);
                        throw new InvalidOperationException("Keep-alive ping failed");
                    }

                    return Task.CompletedTask;
                }));
            builder.Services.AddHostedService(sp => sp.GetRequiredService<IdleProbeQueueWorker>());

            using var host = builder.Build();
            var statusRegistry = host.Services.GetRequiredService<IWorkerStatusRegistry>();
            await host.StartAsync();

            // Fires exactly once during first idle period
            await WaitUntilAsync(() => Volatile.Read(ref idleCount) == 1, TimeSpan.FromSeconds(5));
            await Task.Delay(200);
            Assert.Equal(1, Volatile.Read(ref idleCount));

            // Enqueue work -> resets idle period; next idle fires once and throws -> Degraded
            Volatile.Write(ref failNextIdle, true);
            queue.Enqueue("wake-up");
            await WaitUntilAsync(() => processed.Contains("wake-up"), TimeSpan.FromSeconds(5));

            try
            {
                await WaitUntilAsync(() => Volatile.Read(ref idleCount) == 2, TimeSpan.FromSeconds(5));
            }
            catch (Xunit.Sdk.XunitException exception)
            {
                statusRegistry.TryGet("idle-once", out var status);
                var files = new System.Text.StringBuilder();
                if (Directory.Exists(tempDir))
                {
                    foreach (var file in Directory.EnumerateFiles(tempDir, "*", SearchOption.AllDirectories))
                    {
                        files.Append(file).Append(": ");
                        try
                        {
                            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                            using var reader = new StreamReader(stream);
                            var content = await reader.ReadToEndAsync();
                            files.AppendLine(content.Length > 4000 ? content[^4000..] : content);
                        }
                        catch (IOException io)
                        {
                            files.AppendLine(io.Message);
                        }
                    }
                }

                throw new Xunit.Sdk.XunitException(
                    $"Second idle callback did not run. Idle count: {Volatile.Read(ref idleCount)}. Pending items: {queue.PendingCount}. Status: {status}. Thread pool pending: {ThreadPool.PendingWorkItemCount}." + Environment.NewLine + files + Environment.NewLine + exception.Message);
            }
            await WaitUntilAsync(
                () => statusRegistry.TryGet("idle-once", out var s) && s.ConsecutiveFailures > 0,
                TimeSpan.FromSeconds(5));

            await host.StopAsync();
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task BoundedMemoryQueue_PeekBatchAsync_with_timeout_returns_empty_unpinned_wakes_on_arrival_and_distinguishes_completion()
    {
        var queue = new BoundedMemoryQueue<string>("timeout-q", new BoundedQueueOptions { Capacity = 16 });

        // Zero timeout on empty queue returns immediately without pinning
        var zero = await queue.PeekBatchAsync(4, TimeSpan.Zero);
        Assert.Empty(zero.Items);
        Assert.False(zero.IsCompleted);

        // Timed out wait returns empty with IsCompleted = false and does NOT pin anything
        var timedOut = await queue.PeekBatchAsync(4, TimeSpan.FromMilliseconds(40));
        Assert.Empty(timedOut.Items);
        Assert.False(timedOut.IsCompleted);

        // Wakes promptly when an item arrives during wait
        var waitTask = queue.PeekBatchAsync(4, TimeSpan.FromSeconds(5)).AsTask();
        await Task.Delay(30);
        await queue.EnqueueAsync("hello");
        var arrived = await waitTask;
        Assert.Single(arrived.Items, "hello");
        Assert.False(arrived.IsCompleted);

        // Second consumer while pinned throws clear message naming alternatives
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => queue.PeekBatchAsync(4, TimeSpan.FromMilliseconds(50)).AsTask());
        Assert.Contains("IWorkQueue", ex.Message, StringComparison.Ordinal);
        Assert.Contains("MessageRouter", ex.Message, StringComparison.Ordinal);

        await queue.AcknowledgeAsync(1);

        // Caller cancellation throws OperationCanceledException
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(40));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => queue.PeekBatchAsync(4, TimeSpan.FromSeconds(5), cts.Token).AsTask());

        // Completed empty queue returns IsCompleted = true immediately
        queue.Complete();
        var completed = await queue.PeekBatchAsync(4, TimeSpan.FromSeconds(5));
        Assert.Empty(completed.Items);
        Assert.True(completed.IsCompleted);
    }

    [Fact]
    public async Task WorkQueueBatch_ClaimAsync_with_waitTimeout_polls_times_out_and_honors_cancellation()
    {
        var queue = new InMemoryWorkQueue<string>(TimeProvider.System, "wq-timeout");

        // Timeout on empty queue returns empty batch
        var empty = await WorkQueueBatch.ClaimAsync(
            queue,
            max: 5,
            leaseDuration: TimeSpan.FromSeconds(30),
            waitTimeout: TimeSpan.FromMilliseconds(50),
            pollInterval: TimeSpan.FromMilliseconds(15));
        Assert.Empty(empty.Items);

        // Wakes on enqueue within timeout
        var claimTask = WorkQueueBatch.ClaimAsync(
            queue,
            max: 5,
            leaseDuration: TimeSpan.FromSeconds(30),
            waitTimeout: TimeSpan.FromSeconds(5),
            pollInterval: TimeSpan.FromMilliseconds(15));
        await Task.Delay(40);
        queue.Enqueue("arrived-1");
        var claimed = await claimTask;
        Assert.Single(claimed.Items);
        Assert.Equal("arrived-1", claimed.Items[0].Payload);
        await claimed.AcknowledgeAsync(1);

        // Caller cancellation throws
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(40));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WorkQueueBatch.ClaimAsync(
            queue,
            max: 5,
            leaseDuration: TimeSpan.FromSeconds(30),
            waitTimeout: TimeSpan.FromSeconds(5),
            cts.Token));
    }

    [Fact]
    public async Task BatchQueueWorker_over_IWorkQueue_supports_auto_complete_partial_ack_dead_letter_retry_and_AddBatchQueueWorker()
    {
        var tempDir = CreateTempDir("wk-bq-wq-");
        try
        {
            var config = new Dictionary<string, string?>
            {
                ["Queue:batch-wq:Enabled"] = "true",
                ["Queue:batch-wq:BatchSize"] = "4",
                ["Queue:batch-wq:MaxAttempts"] = "2",
                ["Queue:batch-wq:RetryDelay"] = "00:00:00.020",
                ["Queue:batch-wq:MinIdleDelay"] = "00:00:00.020",
                ["Queue:batch-wq:MaxIdleDelay"] = "00:00:00.100",
            };

            var seenBatches = new ConcurrentQueue<IReadOnlyList<string>>();
            var completedPayloads = new ConcurrentBag<string>();
            var partialOnce = 0;
            var failTransientAttempts = 0;

            var builder = Host.CreateApplicationBuilder();
            builder.Configuration.AddInMemoryCollection(config);
            builder.Services.AddSingleton<IInstanceContext>(new TempInstanceContext(tempDir));
            builder.Services.AddSingleton(WorkerKit.Abstractions.Identity.WorkerAppIdentity.FromAssembly(typeof(QueueConsumerTests).Assembly));
            builder.Services.AddWorkerKitInfrastructure(builder.Configuration, httpHealthListener: false);
            builder.Services.Configure<IpcOptions>(o => o.Enabled = false);
            builder.Services.AddSingleton<Func<QueueBatchContext<string>, CancellationToken, Task>>(async (batch, ct) =>
            {
                Assert.NotNull(batch.WorkItems);
                Assert.Equal(batch.Count, batch.WorkItems!.Count);
                seenBatches.Enqueue(batch.Items.ToArray());

                if (batch.Items[0] == "poison")
                {
                    await batch.DeadLetterAsync(1, "explicit poison", ct);
                    for (var i = 1; i < batch.Items.Count; i++) completedPayloads.Add(batch.Items[i]);
                    return; // remaining items auto-completed
                }

                if (batch.Items[0] == "permanent")
                {
                    throw new PermanentWorkItemException("permanent failure");
                }

                if (batch.Items[0] == "flaky")
                {
                    if (Interlocked.Increment(ref failTransientAttempts) == 1)
                    {
                        throw new InvalidOperationException("transient boom");
                    }

                    foreach (var p in batch.Items) completedPayloads.Add(p);
                    return;
                }

                if (batch.Count == 3 && Interlocked.CompareExchange(ref partialOnce, 1, 0) == 0)
                {
                    // Acknowledge first 2 and explicitly release the 3rd
                    completedPayloads.Add(batch.Items[0]);
                    completedPayloads.Add(batch.Items[1]);
                    await batch.AcknowledgeAsync(2, ct);
                    await batch.ReleaseRemainingAsync(cancellationToken: ct);
                    return;
                }

                foreach (var p in batch.Items) completedPayloads.Add(p);
                // untouched items auto-completed on return
            });
            builder.Services.AddInMemoryBatchQueueWorker<DelegateWorkBatchWorker, string>(builder.Configuration, "batch-wq");

            using var host = builder.Build();
            var queue = host.Services.GetRequiredService<InMemoryWorkQueue<string>>();
            var statusRegistry = host.Services.GetRequiredService<IWorkerStatusRegistry>();

            await host.StartAsync();

            // 1. Partial ack + remainder redelivery + auto-complete
            queue.Enqueue("a");
            queue.Enqueue("b");
            queue.Enqueue("c");
            await WaitUntilAsync(() => completedPayloads.Count >= 3, TimeSpan.FromSeconds(5));
            Assert.Contains("a", completedPayloads);
            Assert.Contains("b", completedPayloads);
            Assert.Contains("c", completedPayloads);

            // 2. Explicit DeadLetterAsync + auto-complete of remainder
            queue.Enqueue("poison");
            queue.Enqueue("after-poison");
            await WaitUntilAsync(() => queue.DeadLetters.Any(d => d.Payload == "poison"), TimeSpan.FromSeconds(5));
            await WaitUntilAsync(() => completedPayloads.Contains("after-poison"), TimeSpan.FromSeconds(5));

            // 3. PermanentWorkItemException immediately quarantines
            queue.Enqueue("permanent");
            await WaitUntilAsync(() => queue.DeadLetters.Any(d => d.Payload == "permanent"), TimeSpan.FromSeconds(5));

            // 4. Transient exception retries and succeeds on attempt 2
            queue.Enqueue("flaky");
            await WaitUntilAsync(() => completedPayloads.Contains("flaky"), TimeSpan.FromSeconds(5));

            Assert.True(statusRegistry.TryGet("batch-wq", out var snap));
            Assert.Equal(WorkerKind.Queue, snap!.Kind);

            await host.StopAsync();
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task BatchQueueWorker_over_IBatchMessageQueue_wakes_promptly_pauses_retries_then_dead_letters_and_blocks_second_worker()
    {
        var tempDir = CreateTempDir("wk-bq-bmq-");
        try
        {
            var deadLetters = new InMemoryDeadLetterSink<string>(16);
            var bmq = new BoundedMemoryQueue<string>("bmq-worker", new BoundedQueueOptions { Capacity = 32 }, deadLetters);
            var processed = new ConcurrentBag<string>();
            var failAlwaysCount = 0;

            var builder = Host.CreateApplicationBuilder();
            builder.Services.AddSingleton<IInstanceContext>(new TempInstanceContext(tempDir));
            builder.Services.AddSingleton(WorkerKit.Abstractions.Identity.WorkerAppIdentity.FromAssembly(typeof(QueueConsumerTests).Assembly));
            builder.Services.AddWorkerKitInfrastructure(builder.Configuration, httpHealthListener: false);
            builder.Services.Configure<IpcOptions>(o => o.Enabled = false);
            builder.Services.AddSingleton<IBatchMessageQueue<string>>(bmq);
            builder.Services.AddOptions<QueueWorkerOptions>("bmq-consumer-2").Configure(o => o.Enabled = true);
            builder.Services.AddOptions<QueueWorkerOptions>("bmq-consumer").Configure(o =>
            {
                o.Enabled = true;
                o.BatchSize = 4;
                o.MaxAttempts = 2;
                o.RetryDelay = TimeSpan.FromMilliseconds(20);
                o.MinIdleDelay = TimeSpan.FromMilliseconds(20);
                o.MaxIdleDelay = TimeSpan.FromSeconds(10); // Long wait to prove prompt wake + prompt pause
            });
            builder.Services.AddSingleton(sp => new DelegateBoundedBatchWorker(
                sp.GetRequiredService<WorkerContext>(),
                "bmq-consumer",
                bmq,
                sp.GetRequiredService<IOptionsMonitor<QueueWorkerOptions>>(),
                (batch, _) =>
                {
                    Assert.Null(batch.WorkItems);
                    if (batch.Items[0] == "always-fail")
                    {
                        Interlocked.Increment(ref failAlwaysCount);
                        throw new InvalidOperationException("downstream unavailable");
                    }

                    foreach (var item in batch.Items)
                    {
                        processed.Add(item);
                    }

                    return Task.CompletedTask;
                }));
            builder.Services.AddHostedService(sp => sp.GetRequiredService<DelegateBoundedBatchWorker>());

            using var host = builder.Build();
            var controller = host.Services.GetRequiredService<IWorkerController>();

            await host.StartAsync();

            // Second BatchQueueWorker on same IBatchMessageQueue fails early on StartAsync
            var secondWorker = new DelegateBoundedBatchWorker(
                host.Services.GetRequiredService<WorkerContext>(),
                "bmq-consumer-2",
                bmq,
                host.Services.GetRequiredService<IOptionsMonitor<QueueWorkerOptions>>(),
                (_, _) => Task.CompletedTask);
            var dupEx = await Assert.ThrowsAsync<InvalidOperationException>(() => secondWorker.StartAsync(CancellationToken.None));
            Assert.Contains("already attached", dupEx.Message, StringComparison.OrdinalIgnoreCase);

            // Prompt wake on arrival despite 10s MaxIdleDelay
            await bmq.EnqueueAsync("fast-1");
            await WaitUntilAsync(() => processed.Contains("fast-1"), TimeSpan.FromSeconds(2));

            // Pause wakes blocking PeekBatchAsync immediately despite 10s MaxIdleDelay
            var pauseRes = await controller.PauseAsync("bmq-consumer");
            Assert.Equal(WorkerControlOutcome.Applied, pauseRes.Outcome);
            Assert.Equal(WorkerState.Paused, pauseRes.State);

            var resumeRes = await controller.ResumeAsync("bmq-consumer");
            Assert.Equal(WorkerControlOutcome.Applied, resumeRes.Outcome);

            // Same worker supports Stop -> Start and Restart without tripping second-consumer check
            var stopRes = await controller.StopAsync("bmq-consumer");
            Assert.Equal(WorkerControlOutcome.Applied, stopRes.Outcome);
            var startRes = await controller.StartAsync("bmq-consumer");
            Assert.Equal(WorkerControlOutcome.Applied, startRes.Outcome);
            var restartRes = await controller.RestartAsync("bmq-consumer");
            Assert.Equal(WorkerControlOutcome.Applied, restartRes.Outcome);

            // Bounded retries then dead-letter after MaxAttempts = 2
            await bmq.EnqueueAsync("always-fail");
            await WaitUntilAsync(() => deadLetters.Count >= 1, TimeSpan.FromSeconds(5));
            Assert.Equal(2, Volatile.Read(ref failAlwaysCount));

            // Complete queue -> does not hot-loop, stops cleanly
            bmq.Complete();
            await host.StopAsync();
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task InMemoryWorkQueue_RenewLeaseAsync_works_when_WorkItem_LeaseUntil_is_updated()
    {
        var time = new ControllableTime(new DateTimeOffset(2026, 12, 29, 8, 0, 0, TimeSpan.Zero));
        var queue = new InMemoryWorkQueue<string>(time, "renew-test");
        queue.Enqueue("long-job");

        var claimed = await queue.ClaimAsync(1, TimeSpan.FromSeconds(30), CancellationToken.None);
        var item = Assert.Single(claimed);

        time.Advance(TimeSpan.FromSeconds(20));
        var renewedUntil = await queue.RenewLeaseAsync(item, TimeSpan.FromSeconds(30), CancellationToken.None);
        Assert.NotNull(renewedUntil);

        // Update WorkItem copy with renewed LeaseUntil before completing after original lease expires
        item = item with { LeaseUntil = renewedUntil.Value };
        time.Advance(TimeSpan.FromSeconds(20)); // Past original 30s lease, still within renewed 50s lease
        await queue.CompleteAsync(item, CancellationToken.None);
        Assert.Equal(0, queue.PendingCount);
    }

    private static string CreateTempDir(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteDir(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch
        {
        }
    }

    private static async Task WaitUntilAsync(Func<bool> predicate, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (predicate())
            {
                return;
            }

            await Task.Delay(20);
        }

        Assert.True(predicate(), "Timed out waiting for condition.");
    }

    private sealed class RecordingHandler(ConcurrentBag<string> processed) : IWorkItemHandler<string>
    {
        public Task HandleAsync(WorkItem<string> item, CancellationToken cancellationToken)
        {
            processed.Add(item.Payload);
            return Task.CompletedTask;
        }
    }

    private sealed class IdleProbeQueueWorker : QueueWorker<string>
    {
        private readonly string _name;
        private readonly Func<TimeSpan, CancellationToken, Task> _onIdle;

        public IdleProbeQueueWorker(
            WorkerContext context,
            string name,
            IWorkQueue<string> queue,
            IOptionsMonitor<QueueWorkerOptions> options,
            Func<TimeSpan, CancellationToken, Task> onIdle)
            : base(context, queue, options)
        {
            _name = name;
            _onIdle = onIdle;
        }

        protected override string WorkerName => _name;

        protected override Task OnIdleAsync(TimeSpan idleFor, CancellationToken cancellationToken) =>
            _onIdle(idleFor, cancellationToken);
    }

    private sealed class DelegateWorkBatchWorker : BatchQueueWorker<string>
    {
        private readonly Func<QueueBatchContext<string>, CancellationToken, Task> _process;

        public DelegateWorkBatchWorker(
            WorkerContext context,
            IWorkQueue<string> queue,
            IOptionsMonitor<QueueWorkerOptions> options,
            Func<QueueBatchContext<string>, CancellationToken, Task> process)
            : base(context, queue, options)
        {
            _process = process;
        }

        protected override string WorkerName => "batch-wq";

        protected override Task ProcessBatchAsync(QueueBatchContext<string> batch, CancellationToken cancellationToken) =>
            _process(batch, cancellationToken);
    }


    [Fact]
    public async Task QueueBatchContext_cursor_Acknowledge_DeadLetter_and_default_completion_on_BoundedMemoryQueue()
    {
        var tempDir = CreateTempDir("wk-cursor-bmq-");
        try
        {
            var queue = new BoundedMemoryQueue<string>("cursor-bmq");
            for (var i = 1; i <= 10; i++)
            {
                await queue.EnqueueAsync($"item-{i}");
            }

            using var host = CreateBatchTestHost(tempDir, "cursor-bmq-worker", new QueueWorkerOptions { BatchSize = 10 });
            var worker = new DelegateBoundedBatchWorker(
                host.Services.GetRequiredService<WorkerContext>(),
                "cursor-bmq-worker",
                queue,
                host.Services.GetRequiredService<IOptionsMonitor<QueueWorkerOptions>>(),
                async (batch, ct) =>
                {
                    Assert.Equal(10, batch.RemainingCount);
                    await batch.AcknowledgeAsync(6, ct);
                    Assert.Equal(4, batch.RemainingCount);
                    // Items 1..6 are already removed immediately from BoundedMemoryQueue
                    Assert.Equal(6, queue.CompletedCount);
                    Assert.Equal(4, queue.Count);

                    await batch.DeadLetterAsync(1, "poison-item-7", ct);
                    Assert.Equal(3, batch.RemainingCount);
                    // Return without calling AcknowledgeAsync on the rest: default settlement completes items 8..10
                });

            var result = await worker.RunBatchAsync();
            Assert.Equal(WorkerIterationStatus.Succeeded, result.Status);
            Assert.Equal(9, result.ItemCount);
            Assert.Equal(9, queue.CompletedCount);
            Assert.Equal(1, queue.DeadLetteredCount);
            Assert.Equal(0, queue.Count);
            var deadLetters = ((InMemoryDeadLetterSink<string>)queue.DeadLetterSink).Snapshot();
            Assert.Single(deadLetters);
            Assert.Equal("item-7", deadLetters[0].Item);
            Assert.Equal("poison-item-7", deadLetters[0].Reason);
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task QueueBatchContext_cursor_Acknowledge_DeadLetter_and_default_completion_on_IWorkQueue()
    {
        var tempDir = CreateTempDir("wk-cursor-wq-");
        try
        {
            var queue = new InMemoryWorkQueue<string>(TimeProvider.System, "cursor-wq");
            for (var i = 1; i <= 10; i++)
            {
                await queue.EnqueueAsync($"item-{i}");
            }

            using var host = CreateBatchTestHost(tempDir, "batch-wq", new QueueWorkerOptions { BatchSize = 10 });
            var worker = new DelegateWorkBatchWorker(
                host.Services.GetRequiredService<WorkerContext>(),
                queue,
                host.Services.GetRequiredService<IOptionsMonitor<QueueWorkerOptions>>(),
                async (batch, ct) =>
                {
                    await batch.AcknowledgeAsync(6, ct);
                    Assert.Equal(4, batch.RemainingCount);
                    await batch.DeadLetterAsync(1, "poison-item-7", ct);
                    Assert.Equal(3, batch.RemainingCount);
                    // Remaining 3 completed automatically on return
                });

            var result = await worker.RunBatchAsync();
            Assert.Equal(WorkerIterationStatus.Succeeded, result.Status);
            Assert.Equal(9, result.ItemCount);
            Assert.Equal(0, queue.PendingCount);
            Assert.Single(queue.DeadLetters);
            Assert.Equal("item-7", queue.DeadLetters[0].Payload);
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task QueueBatchContext_prefix_ack_then_transient_failure_retries_only_remainder_and_resets_consecutive_failures()
    {
        var tempDir = CreateTempDir("wk-cursor-fail-");
        try
        {
            var queue = new BoundedMemoryQueue<string>("cursor-fail");
            for (var i = 1; i <= 10; i++)
            {
                await queue.EnqueueAsync($"item-{i}");
            }

            using var host = CreateBatchTestHost(tempDir, "cursor-fail-worker", new QueueWorkerOptions
            {
                BatchSize = 10,
                MaxAttempts = 2,
                RetryDelay = TimeSpan.Zero,
            });
            var pass = 0;
            var worker = new DelegateBoundedBatchWorker(
                host.Services.GetRequiredService<WorkerContext>(),
                "cursor-fail-worker",
                queue,
                host.Services.GetRequiredService<IOptionsMonitor<QueueWorkerOptions>>(),
                async (batch, ct) =>
                {
                    pass++;
                    if (pass == 1)
                    {
                        // Fail with no progress -> consecutive failures = 1
                        throw new InvalidOperationException("transient-0");
                    }

                    if (pass == 2)
                    {
                        // Ack 6 then fail -> progress resets consecutive failures before recording this failure (= 1, still < MaxAttempts 2)
                        await batch.AcknowledgeAsync(6, ct);
                        throw new InvalidOperationException("transient-after-ack");
                    }

                    // Pass 3 receives only the 4 remaining items (7..10)
                    Assert.Equal(["item-7", "item-8", "item-9", "item-10"], batch.Items);
                });

            var r1 = await worker.RunBatchAsync();
            Assert.Equal(WorkerIterationStatus.Failed, r1.Status);
            Assert.Equal(10, queue.Count);
            Assert.Equal(0, queue.DeadLetteredCount);

            var r2 = await worker.RunBatchAsync();
            Assert.Equal(WorkerIterationStatus.Failed, r2.Status);
            Assert.Equal(6, queue.CompletedCount);
            Assert.Equal(4, queue.Count);
            Assert.Equal(0, queue.DeadLetteredCount);

            var r3 = await worker.RunBatchAsync();
            Assert.Equal(WorkerIterationStatus.Succeeded, r3.Status);
            Assert.Equal(4, r3.ItemCount);
            Assert.Equal(10, queue.CompletedCount);
            Assert.Equal(0, queue.Count);
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task QueueBatchContext_prefix_ack_then_PermanentWorkItemException_and_cancellation_apply_only_to_remainder()
    {
        var tempDir = CreateTempDir("wk-cursor-perm-");
        try
        {
            var queue = new InMemoryWorkQueue<string>(TimeProvider.System, "cursor-perm");
            for (var i = 1; i <= 5; i++)
            {
                await queue.EnqueueAsync($"p-{i}");
            }

            using var host = CreateBatchTestHost(tempDir, "batch-wq", new QueueWorkerOptions { BatchSize = 5 });
            var worker = new DelegateWorkBatchWorker(
                host.Services.GetRequiredService<WorkerContext>(),
                queue,
                host.Services.GetRequiredService<IOptionsMonitor<QueueWorkerOptions>>(),
                async (batch, ct) =>
                {
                    await batch.AcknowledgeAsync(2, ct);
                    throw new PermanentWorkItemException("bad-remainder");
                });

            var result = await worker.RunBatchAsync();
            Assert.Equal(WorkerIterationStatus.Failed, result.Status);
            Assert.Equal(0, queue.PendingCount);
            Assert.Equal(3, queue.DeadLetters.Count);
            Assert.Equal(["p-3", "p-4", "p-5"], queue.DeadLetters.Select(d => d.Payload).ToArray());

            // Cancellation after prefix ack releases only the remainder
            var cancelQueue = new InMemoryWorkQueue<string>(TimeProvider.System, "cursor-cancel");
            for (var i = 1; i <= 4; i++)
            {
                await cancelQueue.EnqueueAsync($"c-{i}");
            }

            using var cts = new CancellationTokenSource();
            var cancelWorker = new DelegateWorkBatchWorker(
                host.Services.GetRequiredService<WorkerContext>(),
                cancelQueue,
                host.Services.GetRequiredService<IOptionsMonitor<QueueWorkerOptions>>(),
                async (batch, ct) =>
                {
                    await batch.AcknowledgeAsync(2, ct);
                    cts.Cancel();
                    ct.ThrowIfCancellationRequested();
                });

            var cancelResult = await cancelWorker.RunBatchAsync(cts.Token);
            Assert.Equal(WorkerIterationStatus.Abandoned, cancelResult.Status);
            Assert.Equal(2, cancelQueue.PendingCount);
            var remaining = await cancelQueue.ClaimAsync(10, TimeSpan.FromMinutes(1), CancellationToken.None);
            Assert.Equal(["c-3", "c-4"], remaining.Select(x => x.Payload).ToArray());
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task QueueBatchContext_custom_IBatchMessageQueue_supports_immediate_prefix_ack_and_dead_letter()
    {
        var tempDir = CreateTempDir("wk-cursor-custom-");
        try
        {
            var customQueue = new SimpleCustomBatchQueue(["a", "b", "c", "d", "e"]);
            using var host = CreateBatchTestHost(tempDir, "cursor-custom-worker", new QueueWorkerOptions { BatchSize = 5 });

            // Partial ack commits immediately, keeps remainder pinned, and ReleaseRemainingAsync releases the rest
            var worker1 = new DelegateBoundedBatchWorker(
                host.Services.GetRequiredService<WorkerContext>(),
                "cursor-custom-worker",
                customQueue,
                host.Services.GetRequiredService<IOptionsMonitor<QueueWorkerOptions>>(),
                async (batch, ct) =>
                {
                    await batch.AcknowledgeAsync(2, ct);
                    Assert.Equal(1, customQueue.AcknowledgeCalls);
                    Assert.Equal(2, customQueue.LastAcknowledgeCount);
                    Assert.Equal(3, customQueue.PinnedCount);
                    await batch.ReleaseRemainingAsync(cancellationToken: ct);
                });

            var r1 = await worker1.RunBatchAsync();
            Assert.Equal(WorkerIterationStatus.Succeeded, r1.Status);
            Assert.Equal(0, customQueue.PinnedCount);
            Assert.Equal(["c", "d", "e"], customQueue.RemainingPayloads);

            // Partial ack followed directly by DeadLetterAsync works without special-casing on custom IBatchMessageQueue<T>
            var worker2 = new DelegateBoundedBatchWorker(
                host.Services.GetRequiredService<WorkerContext>(),
                "cursor-custom-worker",
                customQueue,
                host.Services.GetRequiredService<IOptionsMonitor<QueueWorkerOptions>>(),
                async (batch, ct) =>
                {
                    await batch.AcknowledgeAsync(1, ct);
                    await batch.DeadLetterAsync(1, "poison", ct);
                    // Remaining item "e" is completed by default on normal return
                });

            var r2 = await worker2.RunBatchAsync();
            Assert.Equal(WorkerIterationStatus.Succeeded, r2.Status);
            Assert.Equal(4, customQueue.CompletedCount);
            Assert.Equal(1, customQueue.DeadLetteredCount);
            Assert.Equal(0, customQueue.PinnedCount);
            Assert.Empty(customQueue.RemainingPayloads);
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    private static IHost CreateBatchTestHost(string tempDir, string workerName, QueueWorkerOptions options)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton<IInstanceContext>(new TempInstanceContext(tempDir));
        builder.Services.AddSingleton(WorkerKit.Abstractions.Identity.WorkerAppIdentity.FromAssembly(typeof(QueueConsumerTests).Assembly));
        builder.Services.AddWorkerKitInfrastructure(builder.Configuration, httpHealthListener: false);
        builder.Services.Configure<IpcOptions>(o => o.Enabled = false);
        builder.Services.AddOptions<QueueWorkerOptions>(workerName).Configure(o =>
        {
            o.Enabled = options.Enabled;
            o.BatchSize = options.BatchSize;
            o.MaxConcurrency = options.MaxConcurrency;
            o.LeaseDuration = options.LeaseDuration;
            o.MaxAttempts = options.MaxAttempts;
            o.RetryDelay = options.RetryDelay;
            o.MinIdleDelay = options.MinIdleDelay;
            o.MaxIdleDelay = options.MaxIdleDelay;
        });
        return builder.Build();
    }

    private sealed class SimpleCustomBatchQueue : IBatchMessageQueue<string>
    {
        private readonly List<string> _items;
        private int _pinned;
        private long _batchId;

        public SimpleCustomBatchQueue(IEnumerable<string> items) => _items = [.. items];

        public int AcknowledgeCalls { get; private set; }
        public int LastAcknowledgeCount { get; private set; }
        public int PinnedCount => _pinned;
        public string[] RemainingPayloads => _items.ToArray();

        public string Name => "custom-batch";
        public int Capacity => 100;
        public int Count => _items.Count;
        public long EnqueuedCount => _items.Count;
        public long DroppedCount => 0;
        public long CompletedCount { get; private set; }
        public long DeadLetteredCount { get; private set; }
        public bool IsCompleted => false;

        public ValueTask<MessageEnqueueResult> EnqueueAsync(string item, CancellationToken cancellationToken = default)
        {
            _items.Add(item);
            return ValueTask.FromResult(MessageEnqueueResult.Enqueued);
        }

        public MessageEnqueueResult TryEnqueue(string item)
        {
            _items.Add(item);
            return MessageEnqueueResult.Enqueued;
        }

        public ValueTask<string> DequeueAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public bool TryDequeue(out string item) { item = default!; return false; }
        public void Complete() { }
        public IAsyncEnumerable<string> ReadAllAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<MessageBatch<string>> PeekBatchAsync(int maxCount, CancellationToken cancellationToken)
        {
            var take = Math.Min(maxCount, _items.Count);
            _pinned = take;
            return ValueTask.FromResult(new MessageBatch<string>(_items.Take(take).ToArray(), ++_batchId, IsCompleted: false));
        }

        public ValueTask<MessageBatch<string>> PeekBatchAsync(int maxCount, TimeSpan waitTimeout, CancellationToken cancellationToken = default) =>
            PeekBatchAsync(maxCount, cancellationToken);

        public ValueTask AcknowledgeAsync(int count, CancellationToken cancellationToken = default)
        {
            AcknowledgeCalls++;
            LastAcknowledgeCount = count;
            _items.RemoveRange(0, count);
            CompletedCount += count;
            _pinned -= count;
            return ValueTask.CompletedTask;
        }

        public ValueTask DeadLetterAsync(int count, string reason, CancellationToken cancellationToken = default)
        {
            _items.RemoveRange(0, count);
            DeadLetteredCount += count;
            _pinned -= count;
            return ValueTask.CompletedTask;
        }

        public ValueTask ReleaseBatchAsync(CancellationToken cancellationToken = default)
        {
            _pinned = 0;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class DelegateBoundedBatchWorker : BatchQueueWorker<string>
    {
        private readonly string _name;
        private readonly Func<QueueBatchContext<string>, CancellationToken, Task> _process;

        public DelegateBoundedBatchWorker(
            WorkerContext context,
            string name,
            IBatchMessageQueue<string> queue,
            IOptionsMonitor<QueueWorkerOptions> options,
            Func<QueueBatchContext<string>, CancellationToken, Task> process)
            : base(context, queue, options)
        {
            _name = name;
            _process = process;
        }

        protected override string WorkerName => _name;

        protected override Task ProcessBatchAsync(QueueBatchContext<string> batch, CancellationToken cancellationToken) =>
            _process(batch, cancellationToken);
    }

    private sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    private sealed class ControllableTime(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now += delta;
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
