using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using WorkerKit.Abstractions.Identity;
using WorkerKit.Abstractions.Instances;
using WorkerKit.Abstractions.Pipeline;
using WorkerKit.Abstractions.Queues;
using WorkerKit.Hosting.DependencyInjection;
using WorkerKit.Hosting.Pipeline;
using WorkerKit.Hosting.Workers;

namespace WorkerKit.Hosting.Tests;

public sealed class PipelineTests
{
    [Fact]
    public async Task BoundedMemoryQueue_supports_wait_dropNewest_dropOldest_and_dropWrite()
    {
        // DropNewest
        var dropNewest = new BoundedMemoryQueue<int>("dn", new BoundedQueueOptions { Capacity = 2, FullMode = BoundedQueueFullMode.DropNewest });
        Assert.Equal(MessageEnqueueResult.Enqueued, dropNewest.TryEnqueue(1));
        Assert.Equal(MessageEnqueueResult.Enqueued, dropNewest.TryEnqueue(2));
        Assert.Equal(MessageEnqueueResult.DroppedNewest, dropNewest.TryEnqueue(3));
        Assert.Equal(1, dropNewest.DroppedCount);
        Assert.True(dropNewest.TryDequeue(out var first));
        Assert.Equal(1, first);

        // DropWrite
        var dropWrite = new BoundedMemoryQueue<int>("dw", new BoundedQueueOptions { Capacity = 1, FullMode = BoundedQueueFullMode.DropWrite });
        Assert.Equal(MessageEnqueueResult.Enqueued, await dropWrite.EnqueueAsync(10));
        Assert.Equal(MessageEnqueueResult.DroppedWrite, await dropWrite.EnqueueAsync(20));
        await Assert.ThrowsAsync<WorkQueueFullException>(() => ((IWorkQueueWriter<int>)dropWrite).EnqueueAsync(30));

        // DropOldest preserves pinned batch items and only evicts oldest unpeeked item
        var dropOldest = new BoundedMemoryQueue<int>("do", new BoundedQueueOptions { Capacity = 3, FullMode = BoundedQueueFullMode.DropOldest });
        await dropOldest.EnqueueAsync(1);
        await dropOldest.EnqueueAsync(2);
        await dropOldest.EnqueueAsync(3);
        var batch = await dropOldest.PeekBatchAsync(1); // pins item 1
        Assert.Equal([1], batch.Items);
        Assert.Equal(MessageEnqueueResult.DroppedOldest, dropOldest.TryEnqueue(4)); // must drop 2 (oldest unpeeked), NOT 1!
        await dropOldest.AcknowledgeAsync(1); // removes 1
        Assert.True(dropOldest.TryDequeue(out var next1));
        Assert.True(dropOldest.TryDequeue(out var next2));
        Assert.Equal(3, next1);
        Assert.Equal(4, next2);

        // Wait with EnqueueTimeout returns DroppedWrite on expiry
        var waitQueue = new BoundedMemoryQueue<int>("wt", new BoundedQueueOptions
        {
            Capacity = 1,
            FullMode = BoundedQueueFullMode.Wait,
            EnqueueTimeout = TimeSpan.FromMilliseconds(50),
        });
        Assert.Equal(MessageEnqueueResult.Enqueued, await waitQueue.EnqueueAsync(100));
        Assert.Equal(MessageEnqueueResult.DroppedWrite, await waitQueue.EnqueueAsync(200));
    }

    [Fact]
    public async Task BoundedMemoryQueue_pinned_batch_partial_ack_dead_letter_release_and_single_consumer_guard()
    {
        var sink = new InMemoryDeadLetterSink<string>(capacity: 5);
        var queue = new BoundedMemoryQueue<string>("batch-q", new BoundedQueueOptions { Capacity = 10 }, sink);
        await queue.EnqueueAsync("a");
        await queue.EnqueueAsync("b");
        await queue.EnqueueAsync("poison");
        await queue.EnqueueAsync("c");

        var batch1 = await queue.PeekBatchAsync(3);
        Assert.Equal(["a", "b", "poison"], batch1.Items);

        // Concurrent PeekBatchAsync is rejected
        await Assert.ThrowsAsync<InvalidOperationException>(() => queue.PeekBatchAsync(1).AsTask());

        // Partial ack confirms first 2 and keeps "poison" pinned in the active batch
        await queue.AcknowledgeAsync(2);
        Assert.Equal(2, queue.CompletedCount);
        Assert.Equal(2, queue.Count);

        // Batch is still active while "poison" remains pinned
        await Assert.ThrowsAsync<InvalidOperationException>(() => queue.PeekBatchAsync(1).AsTask());

        // Dead-letter the remaining pinned item ("poison") directly in the same batch, ending the batch
        await queue.DeadLetterAsync(1, "malformed");
        Assert.Equal(1, queue.DeadLetteredCount);
        var dl = Assert.Single(sink.Snapshot());
        Assert.Equal("poison", dl.Item);
        Assert.Equal("malformed", dl.Reason);

        // Next peek gets "c"
        var batch2 = await queue.PeekBatchAsync(2);
        Assert.Equal(["c"], batch2.Items);

        // Release remaining pinned item ("c") back to head
        await queue.ReleaseBatchAsync();
        Assert.Equal(1, queue.Count);

        // Complete and drain via ReadAllAsync
        queue.Complete();
        Assert.Equal(MessageEnqueueResult.Completed, queue.TryEnqueue("late"));

        var drained = new List<string>();
        await foreach (var item in queue.ReadAllAsync())
        {
            drained.Add(item);
        }

        Assert.Equal(["c"], drained);
        var doneBatch = await queue.PeekBatchAsync(4);
        Assert.Empty(doneBatch.Items);
        Assert.True(doneBatch.IsCompleted);
    }

    [Fact]
    public async Task MessageRouter_fans_out_with_predicate_clone_and_required_vs_best_effort()
    {
        var primary = new BoundedMemoryQueue<List<string>>("primary", new BoundedQueueOptions { Capacity = 2, FullMode = BoundedQueueFullMode.Wait });
        var secondary = new BoundedMemoryQueue<List<string>>("secondary", new BoundedQueueOptions { Capacity = 1, FullMode = BoundedQueueFullMode.DropWrite });

        var router = new MessageRouter<List<string>>(
        [
            new MessageRoute<List<string>>("primary", primary, deliveryMode: MessageDeliveryMode.Required, clone: list => [.. list]),
            new MessageRoute<List<string>>("secondary", secondary, predicate: list => list.Count > 0, deliveryMode: MessageDeliveryMode.BestEffort, clone: list => [.. list]),
        ]);

        var first = new List<string> { "hello" };
        var r1 = await router.RouteAsync(first);
        first.Add("mutated");
        Assert.Equal(2, r1.Count);
        Assert.All(r1, r => Assert.True(r.Delivered));

        // Clone isolated the payload
        Assert.True(primary.TryDequeue(out var p1));
        Assert.Equal(["hello"], p1);

        // Secondary is now full (capacity 1); BestEffort drops cleanly while Required still delivers
        var r2 = await router.RouteAsync(["second"]);
        Assert.Equal(2, r2.Count);
        Assert.True(r2[0].Delivered);
        Assert.False(r2[1].Delivered);
        Assert.Equal(MessageEnqueueResult.DroppedWrite, r2[1].Result);

        // Predicate skips secondary on empty list
        var r3 = await router.RouteAsync([]);
        var only = Assert.Single(r3);
        Assert.Equal("primary", only.Route);
        Assert.True(only.Delivered);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Two_phase_shutdown_stops_inputs_drains_queue_then_stops_outputs(bool stopConcurrently)
    {
        var queue = new BoundedMemoryQueue<int>("drain-q", new BoundedQueueOptions { Capacity = 64 });
        var events = new List<string>();
        var gate = new object();
        void Record(string e) { lock (gate) { events.Add(e); } }

        var builder = Host.CreateApplicationBuilder();
        builder.Services.Configure<HostOptions>(o => o.ServicesStopConcurrently = stopConcurrently);
        var tempDir = Path.Combine(Path.GetTempPath(), "wk-pipe-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        builder.Services.AddSingleton<IInstanceContext>(new TestInstance(tempDir));
        builder.Services.AddSingleton(WorkerAppIdentity.FromAssembly(typeof(PipelineTests).Assembly));
        builder.Services.AddWorkerKitInfrastructure(builder.Configuration, httpHealthListener: false);
        builder.Services.Configure<WorkerKit.Hosting.Ipc.IpcOptions>(o => o.Enabled = false);
        builder.Services.AddWorkerPipelineShutdown(builder.Configuration, o =>
        {
            o.InputStopTimeout = TimeSpan.FromSeconds(5);
            o.ShutdownDrainTimeout = TimeSpan.FromSeconds(5);
        });
        builder.Services.AddSingleton(queue);
        builder.Services.AddSingleton<Action<string>>(Record);
        builder.Services.AddHostedService<TestInputWorker>();
        builder.Services.AddHostedService<TestOutputWorker>();

        using var host = builder.Build();
        var coordinator = host.Services.GetRequiredService<IWorkerShutdownCoordinator>();
        coordinator.RegisterQueue(queue);

        await host.StartAsync();

        // Wait until at least 5 items have been enqueued by TestInputWorker
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(5);
        while (queue.EnqueuedCount < 5 && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(15);
        }

        Assert.True(queue.EnqueuedCount >= 5);

        await host.StopAsync();

        Assert.True(coordinator.InputsStopped);
        Assert.True(coordinator.DrainCompleted);
        Assert.Equal(0, queue.Count);
        Assert.Equal(queue.EnqueuedCount, queue.CompletedCount);

        var inputStoppedIndex = events.IndexOf("input-stopped");
        var outputStoppedIndex = events.IndexOf("output-stopped");
        try { Directory.Delete(tempDir, recursive: true); } catch { }
        Assert.True(inputStoppedIndex >= 0 && outputStoppedIndex > inputStoppedIndex,
            $"Expected input-stopped before output-stopped, got: {string.Join(", ", events)}");
    }

    private sealed class TestInputWorker(
        WorkerContext context,
        BoundedMemoryQueue<int> queue,
        Action<string> record)
        : ContinuousWorker(context, "test-input")
    {
        protected override WorkerPipelinePhase ShutdownPhase => WorkerPipelinePhase.Input;

        protected override async Task RunAsync(CancellationToken cancellationToken)
        {
            var i = 0;
            while (!cancellationToken.IsCancellationRequested)
            {
                await queue.EnqueueAsync(++i, cancellationToken);
                await Task.Delay(10, cancellationToken);
            }
        }

        protected override Task OnStoppingAsync(CancellationToken cancellationToken)
        {
            record("input-stopped");
            return Task.CompletedTask;
        }
    }

    private sealed class TestOutputWorker(
        WorkerContext context,
        BoundedMemoryQueue<int> queue,
        Action<string> record)
        : ContinuousWorker(context, "test-output")
    {
        protected override WorkerPipelinePhase ShutdownPhase => WorkerPipelinePhase.Output;

        protected override async Task RunAsync(CancellationToken cancellationToken)
        {
            await foreach (var _ in queue.ReadAllAsync(cancellationToken))
            {
                await Task.Delay(15, cancellationToken);
            }
        }

        protected override Task OnStoppingAsync(CancellationToken cancellationToken)
        {
            record("output-stopped");
            return Task.CompletedTask;
        }
    }

    private sealed class TestInstance(string root) : IInstanceContext
    {
        public string InstanceName => "default";
        public string InstallDirectory => root;
        public string InstanceDirectory => root;
        public string DataDirectory => Path.Combine(root, "data");
        public string LogDirectory => Path.Combine(root, "logs");
        public string TempDirectory => Path.Combine(root, "temp");
        public string ResolvePath(string path) => Path.IsPathRooted(path) ? path : Path.Combine(root, path);
        public void EnsureDirectories() => Directory.CreateDirectory(root);
    }
}
