using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using WorkerKit.Abstractions.Workers;
using WorkerKit.Hosting.DependencyInjection;
using WorkerKit.Hosting.Health;
using WorkerKit.Hosting.Workers;

namespace WorkerKit.Hosting.Tests;

public sealed class ContinuousWorkerTests
{
    [Fact]
    public void RestartPolicy_ComputeDelay_applies_exponential_backoff_cap_and_jitter()
    {
        var policy = new WorkerRestartPolicy
        {
            InitialDelay = TimeSpan.FromSeconds(1),
            MaxDelay = TimeSpan.FromSeconds(10),
            BackoffMultiplier = 2.0,
            JitterRatio = 0.0,
        };

        Assert.Equal(TimeSpan.FromSeconds(1), policy.ComputeDelay(1));
        Assert.Equal(TimeSpan.FromSeconds(2), policy.ComputeDelay(2));
        Assert.Equal(TimeSpan.FromSeconds(4), policy.ComputeDelay(3));
        Assert.Equal(TimeSpan.FromSeconds(8), policy.ComputeDelay(4));
        Assert.Equal(TimeSpan.FromSeconds(10), policy.ComputeDelay(5));
        Assert.Equal(TimeSpan.FromSeconds(10), policy.ComputeDelay(50));

        var jittered = new WorkerRestartPolicy
        {
            InitialDelay = TimeSpan.FromSeconds(10),
            MaxDelay = TimeSpan.FromSeconds(30),
            BackoffMultiplier = 2.0,
            JitterRatio = 0.2,
        };

        Assert.Equal(TimeSpan.FromSeconds(8), jittered.ComputeDelay(1, jitterSample: 0.0));
        Assert.Equal(TimeSpan.FromSeconds(10), jittered.ComputeDelay(1, jitterSample: 0.5));
        Assert.Equal(TimeSpan.FromSeconds(12), jittered.ComputeDelay(1, jitterSample: 1.0));
    }

    [Fact]
    public async Task Unhandled_exception_does_not_crash_host_and_worker_restarts_and_recovers()
    {
        var observer = new CollectingObserver();
        var registry = new WorkerStatusRegistry(TimeProvider.System, observers: [observer]);
        var services = new ServiceCollection().BuildServiceProvider();
        var context = CreateContext(services, registry);

        var attempts = 0;
        var recovered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new DelegateContinuousWorker(
            context,
            "tcp-in",
            new WorkerRestartPolicy
            {
                InitialDelay = TimeSpan.FromMilliseconds(10),
                MaxDelay = TimeSpan.FromMilliseconds(50),
                JitterRatio = 0,
            },
            watchdog: null,
            async (w, ct) =>
            {
                var current = Interlocked.Increment(ref attempts);
                if (current == 1)
                {
                    throw new InvalidOperationException("socket reset");
                }

                w.MarkSuccess();
                w.SetWorkerDetail("connections", "3");
                recovered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            });

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await worker.StartAsync(cts.Token);
        await recovered.Task.WaitAsync(cts.Token);

        Assert.True(registry.TryGet("tcp-in", out var snap));
        Assert.Equal(WorkerState.Running, snap.State);
        Assert.Equal(1, snap.RestartCount);
        Assert.Equal(0, snap.ConsecutiveFailures);
        Assert.Null(snap.LastError);
        Assert.Equal("3", snap.Details["connections"]);

        await worker.StopAsync(CancellationToken.None);
        Assert.Equal(WorkerState.Stopped, worker.State);

        await registry.DisposeAsync();
        Assert.Contains(observer.Events, e => e.ChangeKind == WorkerStateChangeKind.RestartScheduled && e.WorkerName == "tcp-in");
        Assert.Contains(observer.Events, e => e.ChangeKind == WorkerStateChangeKind.Restarted && e.WorkerName == "tcp-in");
    }

    [Fact]
    public async Task Normal_return_without_cancellation_transitions_to_Stopped_without_restarting()
    {
        var registry = new WorkerStatusRegistry(TimeProvider.System);
        var services = new ServiceCollection().BuildServiceProvider();
        var context = CreateContext(services, registry);

        var runs = 0;
        var stoppingCalled = 0;
        var worker = new DelegateContinuousWorker(
            context,
            "oneshot",
            WorkerRestartPolicy.Default,
            watchdog: null,
            (_, _) =>
            {
                Interlocked.Increment(ref runs);
                return Task.CompletedTask;
            },
            onStopping: _ =>
            {
                Interlocked.Increment(ref stoppingCalled);
                return Task.CompletedTask;
            });

        await worker.StartAsync(CancellationToken.None);
        if (worker.ExecuteTask is not null)
        {
            await worker.ExecuteTask.WaitAsync(TimeSpan.FromSeconds(5));
        }

        Assert.Equal(1, runs);
        Assert.Equal(1, stoppingCalled);
        Assert.Equal(WorkerState.Stopped, worker.State);
        Assert.True(registry.TryGet("oneshot", out var snap));
        Assert.Equal(WorkerState.Stopped, snap.State);
        Assert.Equal(0, snap.RestartCount);
    }

    [Fact]
    public async Task PermanentWorkerException_and_IsPermanent_stop_restarting_immediately()
    {
        var observer = new CollectingObserver();
        var registry = new WorkerStatusRegistry(TimeProvider.System, observers: [observer]);
        var services = new ServiceCollection().BuildServiceProvider();
        var context = CreateContext(services, registry);

        var permRuns = 0;
        var w1 = new DelegateContinuousWorker(
            context,
            "perm-ex",
            WorkerRestartPolicy.Default,
            null,
            (_, _) =>
            {
                Interlocked.Increment(ref permRuns);
                throw new PermanentWorkerException("invalid serial port");
            });

        var predRuns = 0;
        var w2 = new DelegateContinuousWorker(
            context,
            "pred-ex",
            new WorkerRestartPolicy { IsPermanent = ex => ex is FormatException },
            null,
            (_, _) =>
            {
                Interlocked.Increment(ref predRuns);
                throw new FormatException("bad config");
            });

        await w1.StartAsync(CancellationToken.None);
        await w2.StartAsync(CancellationToken.None);
        if (w1.ExecuteTask is not null) await w1.ExecuteTask.WaitAsync(TimeSpan.FromSeconds(5));
        if (w2.ExecuteTask is not null) await w2.ExecuteTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, permRuns);
        Assert.Equal(1, predRuns);
        Assert.Equal(WorkerState.Faulted, w1.State);
        Assert.Equal(WorkerState.Faulted, w2.State);

        await registry.DisposeAsync();
        Assert.Contains(observer.Events, e => e.WorkerName == "perm-ex" && e.ChangeKind == WorkerStateChangeKind.PermanentlyFaulted);
        Assert.Contains(observer.Events, e => e.WorkerName == "pred-ex" && e.ChangeKind == WorkerStateChangeKind.PermanentlyFaulted);
    }

    [Fact]
    public async Task MaxRestarts_exhaustion_keeps_faulted_or_stops_host()
    {
        var lifetime = new StubHostLifetime();
        var sc = new ServiceCollection();
        sc.AddSingleton<IHostApplicationLifetime>(lifetime);
        var sp = sc.BuildServiceProvider();
        var registry = new WorkerStatusRegistry(TimeProvider.System);
        var context = CreateContext(sp, registry);

        var runs = 0;
        var worker = new DelegateContinuousWorker(
            context,
            "exhaust-stop",
            new WorkerRestartPolicy
            {
                InitialDelay = TimeSpan.FromMilliseconds(5),
                MaxDelay = TimeSpan.FromMilliseconds(10),
                JitterRatio = 0,
                MaxRestarts = 2,
                OnExhausted = WorkerRestartExhaustedBehavior.StopHost,
            },
            null,
            (_, _) =>
            {
                Interlocked.Increment(ref runs);
                throw new IOException("boom");
            });

        await worker.StartAsync(CancellationToken.None);
        if (worker.ExecuteTask is not null) await worker.ExecuteTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(3, runs); // initial + 2 restarts
        Assert.Equal(WorkerState.Faulted, worker.State);
        Assert.Equal(1, lifetime.StopCalls);
        Assert.True(registry.TryGet("exhaust-stop", out var snap));
        Assert.Equal(2, snap.RestartCount);
    }

    [Fact]
    public async Task ResetAfter_resets_consecutive_restart_window_after_stable_run()
    {
        var registry = new WorkerStatusRegistry(TimeProvider.System);
        var services = new ServiceCollection().BuildServiceProvider();
        var context = CreateContext(services, registry);

        var runs = 0;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new DelegateContinuousWorker(
            context,
            "reset-window",
            new WorkerRestartPolicy
            {
                InitialDelay = TimeSpan.FromMilliseconds(5),
                MaxDelay = TimeSpan.FromMilliseconds(10),
                JitterRatio = 0,
                ResetAfter = TimeSpan.FromMilliseconds(40),
                MaxRestarts = 1,
            },
            null,
            async (_, ct) =>
            {
                var n = Interlocked.Increment(ref runs);
                if (n <= 2)
                {
                    await Task.Delay(60, ct); // exceeds ResetAfter -> resets consecutive counter
                    throw new IOException($"transient-{n}");
                }

                done.TrySetResult();
            });

        await worker.StartAsync(CancellationToken.None);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (worker.ExecuteTask is not null) await worker.ExecuteTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(3, runs);
        Assert.Equal(WorkerState.Stopped, worker.State);
    }

    [Fact]
    public async Task Disabled_worker_reports_Disabled_and_does_not_run()
    {
        var registry = new WorkerStatusRegistry(TimeProvider.System);
        var services = new ServiceCollection().BuildServiceProvider();
        var context = CreateContext(services, registry);

        var runs = 0;
        var worker = new DelegateContinuousWorker(
            context,
            "disabled-worker",
            WorkerRestartPolicy.Default,
            null,
            (_, _) =>
            {
                Interlocked.Increment(ref runs);
                return Task.CompletedTask;
            },
            enabled: false);

        await worker.StartAsync(CancellationToken.None);
        if (worker.ExecuteTask is not null) await worker.ExecuteTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(0, runs);
        Assert.Equal(WorkerState.Disabled, worker.State);
        Assert.True(registry.TryGet("disabled-worker", out var snap));
        Assert.Equal(WorkerState.Disabled, snap.State);
    }

    [Fact]
    public async Task Watchdog_MarkDegraded_triggers_callback_observer_and_auto_clears_on_activity()
    {
        var observer = new CollectingObserver();
        var registry = new WorkerStatusRegistry(TimeProvider.System, observers: [observer]);
        var services = new ServiceCollection().BuildServiceProvider();
        var context = CreateContext(services, registry);

        var inactiveSignal = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resumeGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var clearedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var worker = new DelegateContinuousWorker(
            context,
            "watchdog-degrade",
            WorkerRestartPolicy.Default,
            new ActivityWatchdogOptions
            {
                InactivityTimeout = TimeSpan.FromMilliseconds(40),
                CheckInterval = TimeSpan.FromMilliseconds(15),
                Action = InactivityAction.MarkDegraded,
            },
            async (w, ct) =>
            {
                await resumeGate.Task.WaitAsync(ct);
                w.MarkActivity();
                clearedSignal.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            },
            onInactive: (inactiveFor, _) =>
            {
                inactiveSignal.TrySetResult(inactiveFor);
                return Task.CompletedTask;
            });

        await worker.StartAsync(CancellationToken.None);
        var inactiveFor = await inactiveSignal.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(inactiveFor >= TimeSpan.FromMilliseconds(35));

        // Wait briefly for state transition to Degraded
        await WaitUntilAsync(() => worker.State == WorkerState.Degraded, TimeSpan.FromSeconds(2));
        Assert.Equal(WorkerState.Degraded, worker.State);

        resumeGate.TrySetResult();
        await clearedSignal.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(WorkerState.Running, worker.State);

        await worker.StopAsync(CancellationToken.None);
        await registry.DisposeAsync();
        Assert.Contains(observer.Events, e => e.WorkerName == "watchdog-degrade" && e.ChangeKind == WorkerStateChangeKind.InactivityDetected);
    }

    [Fact]
    public async Task Watchdog_Recycle_cancels_current_run_and_restarts()
    {
        var registry = new WorkerStatusRegistry(TimeProvider.System);
        var services = new ServiceCollection().BuildServiceProvider();
        var context = CreateContext(services, registry);

        var runs = 0;
        var secondRunStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var worker = new DelegateContinuousWorker(
            context,
            "watchdog-recycle",
            new WorkerRestartPolicy
            {
                InitialDelay = TimeSpan.FromMilliseconds(10),
                MaxDelay = TimeSpan.FromMilliseconds(20),
                JitterRatio = 0,
            },
            new ActivityWatchdogOptions
            {
                InactivityTimeout = TimeSpan.FromMilliseconds(40),
                CheckInterval = TimeSpan.FromMilliseconds(15),
                Action = InactivityAction.MarkDegradedAndRecycle,
            },
            async (_, ct) =>
            {
                var n = Interlocked.Increment(ref runs);
                if (n >= 2)
                {
                    secondRunStarted.TrySetResult();
                }

                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            });

        await worker.StartAsync(CancellationToken.None);
        await secondRunStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(runs >= 2);
        Assert.True(registry.TryGet("watchdog-recycle", out var snap));
        Assert.True(snap.RestartCount >= 1);

        await worker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task AddContinuousWorker_binds_options_from_configuration_without_reflection()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Workers:Continuous:maintenance:Enabled"] = "false",
                ["Workers:Continuous:maintenance:Restart:InitialDelay"] = "00:00:03",
                ["Workers:Continuous:maintenance:Restart:MaxDelay"] = "00:00:30",
                ["Workers:Continuous:maintenance:Watchdog:InactivityTimeout"] = "00:02:00",
                ["Workers:Continuous:maintenance:Watchdog:Action"] = "Recycle",
            })
            .Build();

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddLogging();
        services.AddWorkerKitInfrastructure(config, httpHealthListener: false);
        services.AddContinuousWorker<MaintenanceContinuousWorker>(config, "maintenance");

        await using var sp = services.BuildServiceProvider();
        var options = sp.GetRequiredService<IOptionsMonitor<ContinuousWorkerOptions>>().Get("maintenance");
        Assert.False(options.Enabled);
        Assert.Equal(TimeSpan.FromSeconds(3), options.Restart.InitialDelay);
        Assert.Equal(TimeSpan.FromSeconds(30), options.Restart.MaxDelay);
        Assert.Equal(TimeSpan.FromMinutes(2), options.Watchdog.InactivityTimeout);
        Assert.Equal(InactivityAction.Recycle, options.Watchdog.Action);

        var hosted = ActivatorUtilities.CreateInstance<MaintenanceContinuousWorker>(sp);
        await hosted.StartAsync(CancellationToken.None);
        if (hosted.ExecuteTask is not null) await hosted.ExecuteTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(WorkerState.Disabled, hosted.State);
    }

    private static WorkerContext CreateContext(IServiceProvider sp, IWorkerStatusReporter status)
        => new(
            sp.GetRequiredService<IServiceScopeFactory>(),
            new NoOpHeartbeat(),
            new NoOpWorkerIterationObserver(),
            NullLoggerFactory.Instance,
            telemetry: null,
            time: TimeProvider.System,
            status: status);

    private static async Task WaitUntilAsync(Func<bool> predicate, TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (!predicate() && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(10);
        }
    }

    private sealed class MaintenanceContinuousWorker(WorkerContext context) : ContinuousWorker(context, "maintenance")
    {
        protected override Task RunAsync(CancellationToken cancellationToken) => Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
    }

    private sealed class DelegateContinuousWorker : ContinuousWorker
    {
        private readonly WorkerRestartPolicy _policy;
        private readonly ActivityWatchdogOptions? _watchdog;
        private readonly Func<DelegateContinuousWorker, CancellationToken, Task> _run;
        private readonly Func<CancellationToken, Task>? _onStopping;
        private readonly Func<TimeSpan, CancellationToken, Task>? _onInactive;
        private readonly bool _enabled;

        public DelegateContinuousWorker(
            WorkerContext context,
            string name,
            WorkerRestartPolicy policy,
            ActivityWatchdogOptions? watchdog,
            Func<DelegateContinuousWorker, CancellationToken, Task> run,
            Func<CancellationToken, Task>? onStopping = null,
            Func<TimeSpan, CancellationToken, Task>? onInactive = null,
            bool enabled = true)
            : base(context, name)
        {
            _policy = policy;
            _watchdog = watchdog;
            _run = run;
            _onStopping = onStopping;
            _onInactive = onInactive;
            _enabled = enabled;
        }

        protected override bool IsEnabled => _enabled;
        protected override WorkerRestartPolicy RestartPolicy => _policy;
        protected override ActivityWatchdogOptions? WatchdogOptions => _watchdog;
        protected override Task RunAsync(CancellationToken cancellationToken) => _run(this, cancellationToken);
        protected override Task OnStoppingAsync(CancellationToken cancellationToken)
            => _onStopping is null ? Task.CompletedTask : _onStopping(cancellationToken);
        protected override Task OnInactiveAsync(TimeSpan inactiveFor, CancellationToken cancellationToken)
            => _onInactive is null ? Task.CompletedTask : _onInactive(inactiveFor, cancellationToken);

        public void MarkActivity() => ReportActivity();
        public void MarkSuccess() => ReportSuccess();
        public void SetWorkerDetail(string key, string? value) => SetDetail(key, value);
    }

    private sealed class CollectingObserver : IWorkerStateObserver
    {
        private readonly object _gate = new();
        private readonly List<WorkerStateChangedEvent> _events = [];

        public IReadOnlyList<WorkerStateChangedEvent> Events
        {
            get { lock (_gate) return [.. _events]; }
        }

        public ValueTask OnStateChangedAsync(WorkerStateChangedEvent change, CancellationToken cancellationToken)
        {
            lock (_gate) _events.Add(change);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class NoOpHeartbeat : IWorkerHeartbeat
    {
        public void Register(string workerName, TimeSpan interval) { }
        public void Success(string workerName) { }
        public void Failure(string workerName, Exception exception) { }
        public IReadOnlyList<WorkerHeartbeatSnapshot> Snapshot() => [];
    }

    private sealed class StubHostLifetime : IHostApplicationLifetime
    {
        public int StopCalls { get; private set; }
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() => StopCalls++;
    }
}
