using System.Collections.Concurrent;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using WorkerKit.Abstractions.Instances;
using WorkerKit.Abstractions.Queues;
using WorkerKit.Abstractions.Workers;
using WorkerKit.Hosting.DependencyInjection;
using WorkerKit.Hosting.Ipc;
using WorkerKit.Hosting.Queues;
using WorkerKit.Hosting.Workers;

namespace WorkerKit.Hosting.Tests;

public sealed class AttemptCountingWorkerTests
{
    [Fact]
    public async Task Single_worker_shutdown_returns_the_attempt_and_a_failed_handler_keeps_it()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "wk-attempt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var builder = CreateBuilder(tempDir, "single", new Dictionary<string, string?>
            {
                ["Queue:single:Enabled"] = "true",
                ["Queue:single:AutoRenewLease"] = "false",
                ["Queue:single:MinIdleDelay"] = "00:00:00.020",
                ["Queue:single:MaxIdleDelay"] = "00:00:00.050",
            });
            builder.Services.AddSingleton(started);
            builder.Services.AddInMemoryQueueWorker<ProbeQueueWorker, string, BlockingHandler>(builder.Configuration, "single");
            using var host = builder.Build();
            var queue = host.Services.GetRequiredService<InMemoryWorkQueue<string>>();
            queue.Enqueue("slow");
            await host.StartAsync();
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await host.StopAsync();

            var again = Assert.Single(await queue.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None));
            Assert.Equal("slow", again.Payload);
            Assert.Equal(1, again.Attempt);
        }
        finally
        {
            TryDelete(tempDir);
        }
    }

    [Fact]
    public async Task Single_worker_quarantines_attempt_above_MaxAttempts_without_running_the_handler()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "wk-attempt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var handled = new ConcurrentBag<string>();
            var builder = CreateBuilder(tempDir, "single", new Dictionary<string, string?>
            {
                ["Queue:single:Enabled"] = "true",
                ["Queue:single:MaxAttempts"] = "2",
                ["Queue:single:AutoRenewLease"] = "false",
                ["Queue:single:MinIdleDelay"] = "00:00:00.020",
                ["Queue:single:MaxIdleDelay"] = "00:00:00.050",
            });
            builder.Services.AddSingleton<IWorkItemHandler<string>>(new RecordingHandler(handled));
            builder.Services.AddInMemoryQueueWorker<ProbeQueueWorker, string, RecordingHandler>(builder.Configuration, "single");
            using var host = builder.Build();
            var queue = host.Services.GetRequiredService<InMemoryWorkQueue<string>>();
            queue.Enqueue("crash");
            for (var i = 0; i < 3; i++)
            {
                var claimed = Assert.Single(await queue.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None));
                await queue.ReleaseAsync(claimed, null, CancellationToken.None);
            }

            await host.StartAsync();
            await WaitUntilAsync(() => queue.DeadLetters.Count > 0, TimeSpan.FromSeconds(5));
            await host.StopAsync();

            var dead = Assert.Single(queue.DeadLetters);
            Assert.Equal("crash", dead.Payload);
            Assert.Contains("exceeds MaxAttempts", dead.Reason, StringComparison.Ordinal);
            Assert.Empty(handled);
        }
        finally
        {
            TryDelete(tempDir);
        }
    }

    [Fact]
    public async Task Batch_worker_quarantines_attempt_above_MaxAttempts_and_processes_the_rest()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "wk-attempt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var seen = new ConcurrentBag<string>();
            var builder = CreateBuilder(tempDir, "batch", new Dictionary<string, string?>
            {
                ["Queue:batch:Enabled"] = "true",
                ["Queue:batch:BatchSize"] = "4",
                ["Queue:batch:MaxAttempts"] = "2",
                ["Queue:batch:AutoRenewLease"] = "false",
                ["Queue:batch:MinIdleDelay"] = "00:00:00.020",
                ["Queue:batch:MaxIdleDelay"] = "00:00:00.050",
            });
            builder.Services.AddSingleton<Func<QueueBatchContext<string>, CancellationToken, Task>>((batch, _) =>
            {
                foreach (var item in batch.Items)
                {
                    seen.Add(item);
                }

                return Task.CompletedTask;
            });
            builder.Services.AddInMemoryBatchQueueWorker<DelegateBatchWorker, string>(builder.Configuration, "batch");
            using var host = builder.Build();
            var queue = host.Services.GetRequiredService<InMemoryWorkQueue<string>>();
            queue.Enqueue("crash");
            for (var i = 0; i < 3; i++)
            {
                var claimed = Assert.Single(await queue.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None));
                await queue.ReleaseAsync(claimed, null, CancellationToken.None);
            }

            queue.Enqueue("ok");
            await host.StartAsync();
            await WaitUntilAsync(() => seen.Contains("ok"), TimeSpan.FromSeconds(5));
            await host.StopAsync();

            Assert.DoesNotContain("crash", seen);
            var dead = Assert.Single(queue.DeadLetters);
            Assert.Equal("crash", dead.Payload);
            Assert.Contains("without running the handler", dead.Reason, StringComparison.Ordinal);
        }
        finally
        {
            TryDelete(tempDir);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Batch_worker_shutdown_returns_attempts_of_unfinished_items(bool autoRenew)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "wk-attempt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var builder = CreateBuilder(tempDir, "batch", new Dictionary<string, string?>
            {
                ["Queue:batch:Enabled"] = "true",
                ["Queue:batch:BatchSize"] = "4",
                ["Queue:batch:AutoRenewLease"] = autoRenew ? "true" : "false",
                ["Queue:batch:LeaseDuration"] = "00:00:30",
                ["Queue:batch:RenewInterval"] = "00:00:05",
                ["Queue:batch:MinIdleDelay"] = "00:00:00.020",
                ["Queue:batch:MaxIdleDelay"] = "00:00:00.050",
            });
            builder.Services.AddSingleton<Func<QueueBatchContext<string>, CancellationToken, Task>>(async (_, ct) =>
            {
                started.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            });
            builder.Services.AddInMemoryBatchQueueWorker<DelegateBatchWorker, string>(builder.Configuration, "batch");
            using var host = builder.Build();
            var queue = host.Services.GetRequiredService<InMemoryWorkQueue<string>>();
            queue.Enqueue("a");
            queue.Enqueue("b");
            await host.StartAsync();
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await host.StopAsync();

            var again = await queue.ClaimAsync(4, TimeSpan.FromMinutes(1), CancellationToken.None);
            Assert.Equal(2, again.Count);
            Assert.All(again, item => Assert.Equal(1, item.Attempt));
        }
        finally
        {
            TryDelete(tempDir);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Single_worker_handler_failure_keeps_the_attempt_counted(bool autoRenew)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "wk-attempt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var builder = CreateBuilder(tempDir, "single", new Dictionary<string, string?>
            {
                ["Queue:single:Enabled"] = "true",
                ["Queue:single:AutoRenewLease"] = autoRenew ? "true" : "false",
                ["Queue:single:LeaseDuration"] = "00:00:30",
                ["Queue:single:RenewInterval"] = "00:00:05",
                ["Queue:single:MaxAttempts"] = "10",
                ["Queue:single:RetryDelay"] = "00:00:00.010",
                ["Queue:single:MinIdleDelay"] = "00:00:00.020",
                ["Queue:single:MaxIdleDelay"] = "00:00:00.050",
            });
            builder.Services.AddInMemoryQueueWorker<ProbeQueueWorker, string, FailingHandler>(builder.Configuration, "single");
            using var host = builder.Build();
            var queue = host.Services.GetRequiredService<InMemoryWorkQueue<string>>();
            queue.Enqueue("bad");
            await host.StartAsync();
            await WaitUntilAsync(() => FailingHandler.Calls >= 2, TimeSpan.FromSeconds(5));
            await host.StopAsync();
            Assert.True(FailingHandler.MaxSeenAttempt >= 2, "A failed attempt must stay counted, so the next claim has a higher attempt.");
        }
        finally
        {
            FailingHandler.Reset();
            TryDelete(tempDir);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Single_worker_renewal_mode_shutdown_returns_the_attempt(bool autoRenew)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "wk-attempt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var builder = CreateBuilder(tempDir, "single", new Dictionary<string, string?>
            {
                ["Queue:single:Enabled"] = "true",
                ["Queue:single:AutoRenewLease"] = autoRenew ? "true" : "false",
                ["Queue:single:LeaseDuration"] = "00:00:30",
                ["Queue:single:RenewInterval"] = "00:00:05",
                ["Queue:single:MinIdleDelay"] = "00:00:00.020",
                ["Queue:single:MaxIdleDelay"] = "00:00:00.050",
            });
            builder.Services.AddSingleton(started);
            builder.Services.AddInMemoryQueueWorker<ProbeQueueWorker, string, BlockingHandler>(builder.Configuration, "single");
            using var host = builder.Build();
            var queue = host.Services.GetRequiredService<InMemoryWorkQueue<string>>();
            queue.Enqueue("slow");
            await host.StartAsync();
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await host.StopAsync();

            var again = Assert.Single(await queue.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None));
            Assert.Equal(1, again.Attempt);
        }
        finally
        {
            TryDelete(tempDir);
        }
    }

    [Fact]
    public async Task Custom_queue_without_return_overrides_keeps_the_attempt_on_shutdown()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "wk-attempt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var inner = new InMemoryWorkQueue<string>(TimeProvider.System, "custom");
            var custom = new DefaultReturnQueue(inner);
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var builder = CreateBuilder(tempDir, "single", new Dictionary<string, string?>
            {
                ["Queue:single:Enabled"] = "true",
                ["Queue:single:AutoRenewLease"] = "false",
                ["Queue:single:MinIdleDelay"] = "00:00:00.020",
                ["Queue:single:MaxIdleDelay"] = "00:00:00.050",
            });
            builder.Services.AddSingleton<IWorkQueue<string>>(custom);
            builder.Services.AddSingleton(started);
            builder.Services.AddQueueWorker<ProbeQueueWorker, string, BlockingHandler>(builder.Configuration, "single");
            using var host = builder.Build();
            inner.Enqueue("slow");
            await host.StartAsync();
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await host.StopAsync();

            Assert.True(custom.ReleaseCalls > 0);
            Assert.Equal(0, custom.ReturnCalls);
            var again = Assert.Single(await inner.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None));
            Assert.Equal(2, again.Attempt);
        }
        finally
        {
            TryDelete(tempDir);
        }
    }

    private static HostApplicationBuilder CreateBuilder(string tempDir, string name, Dictionary<string, string?> config)
    {
        _ = name;
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(config);
        builder.Services.AddSingleton<IInstanceContext>(new TempInstanceContext(tempDir));
        builder.Services.AddSingleton(WorkerKit.Abstractions.Identity.WorkerAppIdentity.FromAssembly(typeof(AttemptCountingWorkerTests).Assembly));
        builder.Services.AddWorkerKitInfrastructure(builder.Configuration, httpHealthListener: false);
        builder.Services.Configure<IpcOptions>(o => o.Enabled = false);
        return builder;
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
    }

    private static void TryDelete(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
        }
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

    private sealed class BlockingHandler(TaskCompletionSource started) : IWorkItemHandler<string>
    {
        public async Task HandleAsync(WorkItem<string> item, CancellationToken cancellationToken)
        {
            _ = item;
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }
    }

    private sealed class FailingHandler : IWorkItemHandler<string>
    {
        public static int Calls;

        public static int MaxSeenAttempt;

        public static void Reset()
        {
            Calls = 0;
            MaxSeenAttempt = 0;
        }

        public Task HandleAsync(WorkItem<string> item, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            MaxSeenAttempt = Math.Max(MaxSeenAttempt, item.Attempt);
            throw new InvalidOperationException("boom");
        }
    }

    private sealed class RecordingHandler(ConcurrentBag<string> handled) : IWorkItemHandler<string>
    {
        public Task HandleAsync(WorkItem<string> item, CancellationToken cancellationToken)
        {
            handled.Add(item.Payload);
            return Task.CompletedTask;
        }
    }

    private sealed class ProbeQueueWorker : QueueWorker<string>
    {
        public ProbeQueueWorker(WorkerContext context, IWorkQueue<string> queue, Microsoft.Extensions.Options.IOptionsMonitor<WorkerKit.Abstractions.Options.QueueWorkerOptions> options)
            : base(context, queue, options)
        {
        }

        protected override string WorkerName => "single";
    }

    private sealed class DelegateBatchWorker : BatchQueueWorker<string>
    {
        private readonly Func<QueueBatchContext<string>, CancellationToken, Task> _process;

        public DelegateBatchWorker(
            WorkerContext context,
            IWorkQueue<string> queue,
            Microsoft.Extensions.Options.IOptionsMonitor<WorkerKit.Abstractions.Options.QueueWorkerOptions> options,
            Func<QueueBatchContext<string>, CancellationToken, Task> process)
            : base(context, queue, options)
        {
            _process = process;
        }

        protected override string WorkerName => "batch";

        protected override Task ProcessBatchAsync(QueueBatchContext<string> batch, CancellationToken cancellationToken) =>
            _process(batch, cancellationToken);
    }

    private sealed class DefaultReturnQueue(InMemoryWorkQueue<string> inner) : IWorkQueue<string>
    {
        public int ReleaseCalls;

        public int ReturnCalls => 0;

        public Task<IReadOnlyList<WorkItem<string>>> ClaimAsync(int max, TimeSpan leaseDuration, CancellationToken cancellationToken) =>
            inner.ClaimAsync(max, leaseDuration, cancellationToken);

        public Task CompleteAsync(WorkItem<string> item, CancellationToken cancellationToken) =>
            inner.CompleteAsync(item, cancellationToken);

        public Task ReleaseAsync(WorkItem<string> item, TimeSpan? delay, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref ReleaseCalls);
            return inner.ReleaseAsync(item, delay, cancellationToken);
        }

        public Task FailAsync(WorkItem<string> item, string reason, CancellationToken cancellationToken) =>
            inner.FailAsync(item, reason, cancellationToken);

    }
}
