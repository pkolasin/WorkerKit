using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WorkerKit.Abstractions.Workers;
using WorkerKit.Hosting.Workers;
using WorkerKit.Testing;

namespace WorkerKit.Hosting.Tests;

public sealed class PeriodicWorkerStartupTests
{
    [Fact]
    public async Task Default_runs_the_first_iteration_immediately()
    {
        var worker = new StartupWorker(runOnStartup: true);
        await using var tester = CreateTester(worker);

        await tester.Host.StartAsync();
        await WaitUntil(() => worker.Calls >= 1);
        await tester.Host.StopAsync();
    }

    [Fact]
    public async Task RunOnStartup_false_waits_one_interval_and_registers_the_heartbeat_first()
    {
        var worker = new StartupWorker(runOnStartup: false);
        await using var tester = CreateTester(worker);

        await tester.Host.StartAsync();
        await WaitUntil(() => tester.Services.GetRequiredService<IWorkerHeartbeat>().Snapshot().Any(s => s.Name == "startup"));
        await Task.Delay(100);
        Assert.Equal(0, worker.Calls);
        Assert.Equal(0, worker.StartingCalls);

        tester.Time.Advance(TimeSpan.FromMinutes(1));
        await WaitUntil(() => worker.Calls >= 1);
        Assert.Equal(1, worker.StartingCalls);
        await tester.Host.StopAsync();
    }

    [Fact]
    public async Task Pause_during_the_startup_wait_keeps_the_original_deadline()
    {
        var worker = new StartupWorker(runOnStartup: false);
        await using var tester = CreateTester(worker);
        await tester.Host.StartAsync();
        await WaitUntil(() => tester.Services.GetRequiredService<IWorkerHeartbeat>().Snapshot().Any(s => s.Name == "startup"));
        var controller = tester.Services.GetRequiredService<IWorkerController>();

        tester.Time.Advance(TimeSpan.FromSeconds(20));
        Assert.Equal(WorkerControlOutcome.Applied, (await controller.PauseAsync("startup")).Outcome);
        tester.Time.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(0, worker.Calls);
        Assert.Equal(WorkerControlOutcome.Applied, (await controller.ResumeAsync("startup")).Outcome);

        await WaitUntil(() => worker.Calls >= 1);
        Assert.Equal(1, worker.Calls);
        await tester.Host.StopAsync();
    }

    [Fact]
    public async Task Restart_after_stop_waits_one_interval_again()
    {
        var worker = new StartupWorker(runOnStartup: false);
        await using var tester = CreateTester(worker);
        await tester.Host.StartAsync();
        await WaitUntil(() => tester.Services.GetRequiredService<IWorkerHeartbeat>().Snapshot().Any(s => s.Name == "startup"));
        tester.Time.Advance(TimeSpan.FromMinutes(1));
        await WaitUntil(() => worker.Calls >= 1);
        var controller = tester.Services.GetRequiredService<IWorkerController>();

        var stopped = await controller.StopAsync("startup");
        Assert.Equal(WorkerControlOutcome.Applied, stopped.Outcome);
        Assert.Equal(WorkerState.Stopped, stopped.State);
        var timersBefore = worker.MinuteTimers;
        Assert.Equal(WorkerControlOutcome.Applied, (await controller.StartAsync("startup")).Outcome);
        await WaitUntil(() => worker.MinuteTimers > timersBefore);
        await Task.Delay(50);
        Assert.Equal(1, worker.Calls);

        tester.Time.Advance(TimeSpan.FromSeconds(59));
        await Task.Delay(50);
        Assert.Equal(1, worker.Calls);
        tester.Time.Advance(TimeSpan.FromSeconds(1));
        await WaitUntil(() => worker.Calls >= 2);
        await tester.Host.StopAsync();
    }

    [Fact]
    public async Task RunIterationAsync_ignores_RunOnStartup_false()
    {
        var worker = new StartupWorker(runOnStartup: false);
        await using var tester = CreateTester(worker);
        var resolved = tester.Services.GetServices<IHostedService>().OfType<Instance>().Single();

        var result = await resolved.RunIterationAsync();

        Assert.Equal(WorkerIterationStatus.Succeeded, result.Status);
        Assert.Equal(1, worker.Calls);
    }

    [Fact]
    public async Task Window_mode_ignores_RunOnStartup_false()
    {
        var worker = new StartupWorker(runOnStartup: false, window: Window.DailyAt(new TimeOnly(3, 0), TimeZoneInfo.Utc));
        await using var tester = CreateTester(worker, new DateTimeOffset(2026, 1, 2, 2, 0, 0, TimeSpan.Zero));

        await tester.Host.StartAsync();
        await Task.Delay(100);
        Assert.Equal(0, worker.Calls);

        tester.Time.Advance(TimeSpan.FromHours(1));
        await WaitUntil(() => worker.Calls >= 1);
        await tester.Host.StopAsync();
    }

    private static WorkerAppTester CreateTester(StartupWorker worker, DateTimeOffset? now = null)
    {
        var builder = WorkerAppTester.Create<PeriodicWorkerStartupTests>()
            .ConfigureServices(services =>
            {
                services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(2));
                services.AddSingleton<IHostedService>(sp => worker.Create(
                    sp.GetRequiredService<IServiceScopeFactory>(),
                    sp.GetRequiredService<IWorkerHeartbeat>(),
                    sp.GetRequiredService<IWorkerIterationObserver>(),
                    sp.GetRequiredService<ILoggerFactory>(),
                    new TimerCountingTimeProvider(sp.GetRequiredService<TimeProvider>(), worker)));
            });
        builder.Time.SetUtcNow(now ?? new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero));
        return builder.Build();
    }

    private static async Task WaitUntil(Func<bool> ready)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (!ready())
        {
            await Task.Delay(20, timeout.Token);
        }
    }

    private sealed class StartupWorker(bool runOnStartup, Window? window = null)
    {
        private Instance? _instance;


        public int Calls;

        public int StartingCalls;

        private int _minuteTimers;

        public int MinuteTimers => Volatile.Read(ref _minuteTimers);

        public void OnTimer(TimeSpan dueTime)
        {
            if (dueTime == TimeSpan.FromMinutes(1))
            {
                Interlocked.Increment(ref _minuteTimers);
            }
        }

        public Instance Create(
            IServiceScopeFactory scopes,
            IWorkerHeartbeat heartbeat,
            IWorkerIterationObserver observer,
            ILoggerFactory loggerFactory,
            TimeProvider time)
        {
            _instance = new Instance(new WorkerContext(scopes, heartbeat, observer, loggerFactory, time: time), this, runOnStartup, window);
            return _instance;
        }


    }

    private sealed class TimerCountingTimeProvider(TimeProvider inner, StartupWorker owner) : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone => inner.LocalTimeZone;

        public override long TimestampFrequency => inner.TimestampFrequency;

        public override DateTimeOffset GetUtcNow() => inner.GetUtcNow();

        public override long GetTimestamp() => inner.GetTimestamp();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = inner.CreateTimer(callback, state, dueTime, period);
            owner.OnTimer(dueTime);
            return timer;
        }
    }

    private sealed class Instance(WorkerContext context, StartupWorker owner, bool runOnStartup, Window? window) : PeriodicWorker(context)
    {
        protected override string WorkerName => "startup";

        protected override TimeSpan Interval => TimeSpan.FromMinutes(1);

        protected override bool RunOnStartup => runOnStartup;

        protected override Window? Window => window;

        protected override Task OnStartingAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref owner.StartingCalls);
            return Task.CompletedTask;
        }

        protected override Task<int> RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref owner.Calls);
            return Task.FromResult(1);
        }
    }
}
