using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WorkerKit.Abstractions.Workers;
using WorkerKit.Hosting.Workers;
using WorkerKit.Testing;

namespace WorkerKit.Hosting.Tests;

public sealed class ScheduledWorkerTests
{
    [Fact]
    public async Task RunIteration_runs_immediately_without_waiting_for_the_schedule()
    {
        var calls = 0;
        var observer = new RecordingObserver();
        await using var tester = CreateTester(
            new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero),
            sp => new ProbeWorker(
                sp.GetRequiredService<WorkerContext>(),
                CronSchedule.Parse("0 3 * * *"),
                () => Interlocked.Increment(ref calls)),
            observer);

        var result = await tester.RunIterationAsync<ProbeWorker>();

        Assert.Equal(WorkerIterationStatus.Succeeded, result.Status);
        Assert.Equal("probe", result.WorkerName);
        Assert.Equal(1, result.ItemCount);
        Assert.Equal(1, calls);
        Assert.Equal(new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero), tester.Time.GetUtcNow());
        Assert.Equal(["starting:probe", "succeeded:probe:1"], observer.Events);
        var beat = tester.Services.GetRequiredService<IWorkerHeartbeat>().Snapshot().Single(item => item.Name == "probe");
        Assert.Equal(TimeSpan.FromDays(1), beat.Interval);
        Assert.NotNull(beat.LastSuccess);
    }

    [Fact]
    public async Task RunIteration_records_failure_and_a_later_call_succeeds()
    {
        var calls = 0;
        var observer = new RecordingObserver();
        await using var tester = CreateTester(
            new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero),
            sp => new ProbeWorker(
                sp.GetRequiredService<WorkerContext>(),
                CronSchedule.Parse("0 3 * * *"),
                () =>
                {
                    if (Interlocked.Increment(ref calls) == 1)
                    {
                        throw new InvalidOperationException("boom");
                    }
                }),
            observer);

        var failed = await tester.RunIterationAsync<ProbeWorker>();
        var failedBeat = tester.Services.GetRequiredService<IWorkerHeartbeat>().Snapshot().Single(item => item.Name == "probe");
        var succeeded = await tester.RunIterationAsync<ProbeWorker>();

        Assert.Equal(WorkerIterationStatus.Failed, failed.Status);
        Assert.Equal("boom", failed.Error?.Message);
        Assert.Equal(1, failedBeat.ConsecutiveFailures);
        Assert.Equal(WorkerIterationStatus.Succeeded, succeeded.Status);
        Assert.Equal(2, calls);
        Assert.Contains("failed:probe", observer.Events);
        var beat = tester.Services.GetRequiredService<IWorkerHeartbeat>().Snapshot().Single(item => item.Name == "probe");
        Assert.Equal(0, beat.ConsecutiveFailures);
        Assert.NotNull(beat.LastSuccess);
    }

    [Fact]
    public async Task RunIteration_opens_a_scope_for_the_iteration()
    {
        await using var tester = WorkerAppTester.Create<ScheduledWorkerTests>()
            .ConfigureServices(services =>
            {
                services.AddScoped<ScopedMarker>();
                services.AddSingleton<IHostedService>(sp =>
                    new ScopeWorker(sp.GetRequiredService<WorkerContext>()));
            })
            .Build();
        tester.Time.SetUtcNow(new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero));

        var result = await tester.RunIterationAsync<ScopeWorker>();

        Assert.Equal(WorkerIterationStatus.Succeeded, result.Status);
        Assert.Equal(1, result.ItemCount);
    }

    [Fact]
    public async Task Disabled_hosted_loop_logs_and_skips_the_heartbeat_while_RunIteration_still_runs()
    {
        var calls = 0;
        await using var tester = CreateTester(
            new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero),
            sp => new ProbeWorker(
                sp.GetRequiredService<WorkerContext>(),
                CronSchedule.Parse("0 3 * * *"),
                () => Interlocked.Increment(ref calls),
                enabled: false));

        await tester.Host.StartAsync();
        Assert.Equal(0, Volatile.Read(ref calls));
        Assert.DoesNotContain(
            tester.Services.GetRequiredService<IWorkerHeartbeat>().Snapshot(),
            beat => beat.Name == "probe");
        await tester.Host.StopAsync();

        var result = await tester.RunIterationAsync<ProbeWorker>();

        Assert.Equal(WorkerIterationStatus.Succeeded, result.Status);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Hosted_loop_waits_for_the_next_occurrence_when_RunOnStartup_is_false()
    {
        var calls = 0;
        var timers = new TimerProbe();
        await using var tester = CreateTester(
            new DateTimeOffset(2026, 1, 2, 2, 0, 0, TimeSpan.Zero),
            sp => new ProbeWorker(
                sp.GetRequiredService<WorkerContext>(),
                CronSchedule.Parse("0 3 * * *"),
                () => Interlocked.Increment(ref calls)),
            timers: timers);

        await tester.Host.StartAsync();
        await timers.WaitForTimerAsync(TimeSpan.FromHours(1));
        Assert.Equal(0, Volatile.Read(ref calls));
        var beat = tester.Services.GetRequiredService<IWorkerHeartbeat>().Snapshot().Single(item => item.Name == "probe");
        Assert.Equal(TimeSpan.FromDays(1), beat.Interval);

        tester.Time.Advance(TimeSpan.FromHours(1));
        await WaitUntil(() => Volatile.Read(ref calls) >= 1);
        await timers.WaitForTimerAsync(ScheduledWorker.MaxWaitSlice);
        Assert.Equal(1, Volatile.Read(ref calls));

        tester.Time.Advance(TimeSpan.FromHours(23));
        await Task.Delay(100);
        Assert.Equal(1, Volatile.Read(ref calls));

        tester.Time.Advance(TimeSpan.FromHours(1));
        await WaitUntil(() => Volatile.Read(ref calls) >= 2);
        await tester.Host.StopAsync();
    }

    [Fact]
    public async Task Hosted_loop_runs_immediately_when_RunOnStartup_is_true()
    {
        var calls = 0;
        var timers = new TimerProbe();
        await using var tester = CreateTester(
            new DateTimeOffset(2026, 1, 2, 2, 0, 0, TimeSpan.Zero),
            sp => new ProbeWorker(
                sp.GetRequiredService<WorkerContext>(),
                CronSchedule.Parse("0 3 * * *"),
                () => Interlocked.Increment(ref calls),
                runOnStartup: true),
            timers: timers);

        await tester.Host.StartAsync();
        await WaitUntil(() => Volatile.Read(ref calls) >= 1);

        // The startup tick increments the counter before the loop schedules its next wait.
        // Advancing before the timer exists would move the clock past 03:00 and schedule the next day.
        await timers.WaitForTimerAsync(TimeSpan.FromHours(1));
        Assert.Equal(1, Volatile.Read(ref calls));

        tester.Time.Advance(TimeSpan.FromHours(1));
        await WaitUntil(() => Volatile.Read(ref calls) >= 2);
        await tester.Host.StopAsync();
    }

    [Fact]
    public async Task Hosted_loop_does_not_fire_twice_at_the_same_instant()
    {
        var calls = 0;
        var timers = new TimerProbe();
        await using var tester = CreateTester(
            new DateTimeOffset(2026, 1, 2, 3, 0, 0, TimeSpan.Zero),
            sp => new ProbeWorker(
                sp.GetRequiredService<WorkerContext>(),
                CronSchedule.Parse("* * * * *"),
                () => Interlocked.Increment(ref calls)),
            timers: timers);

        await tester.Host.StartAsync();
        await WaitUntil(() => Volatile.Read(ref calls) >= 1);
        await timers.WaitForTimerAsync(TimeSpan.FromMinutes(1));
        Assert.Equal(1, Volatile.Read(ref calls));

        tester.Time.Advance(TimeSpan.FromMinutes(1));
        await WaitUntil(() => Volatile.Read(ref calls) >= 2);
        await tester.Host.StopAsync();
    }

    [Fact]
    public async Task Annual_schedule_waits_in_chunks_without_overflow()
    {
        var calls = 0;
        await using var tester = CreateTester(
            new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero),
            sp => new ProbeWorker(
                sp.GetRequiredService<WorkerContext>(),
                CronSchedule.Parse("0 0 1 1 *"),
                () => Interlocked.Increment(ref calls)));

        await tester.Host.StartAsync();
        await Task.Delay(150);
        Assert.Equal(0, Volatile.Read(ref calls));
        var beat = tester.Services.GetRequiredService<IWorkerHeartbeat>().Snapshot().Single(item => item.Name == "probe");
        Assert.True(beat.Interval > TimeSpan.FromDays(360));

        for (var day = 0; day < 370 && Volatile.Read(ref calls) < 1; day++)
        {
            tester.Time.Advance(TimeSpan.FromHours(24));
            await Task.Delay(15);
        }

        await WaitUntil(() => Volatile.Read(ref calls) >= 1);
        Assert.True(tester.Time.GetUtcNow() >= new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero));
        await tester.Host.StopAsync();
    }

    [Fact]
    public async Task Six_field_schedule_waits_for_the_seconds_occurrence()
    {
        var calls = 0;
        var timers = new TimerProbe();
        await using var tester = CreateTester(
            new DateTimeOffset(2026, 1, 2, 3, 0, 0, TimeSpan.Zero),
            sp => new ProbeWorker(
                sp.GetRequiredService<WorkerContext>(),
                CronSchedule.Parse("15 0 3 * * *", includeSeconds: true),
                () => Interlocked.Increment(ref calls)),
            timers: timers);

        await tester.Host.StartAsync();
        await timers.WaitForTimerAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(0, Volatile.Read(ref calls));

        tester.Time.Advance(TimeSpan.FromSeconds(15));
        await WaitUntil(() => Volatile.Read(ref calls) >= 1);
        await tester.Host.StopAsync();
    }

    [Fact]
    public async Task Unreachable_schedule_throws_when_the_heartbeat_is_registered()
    {
        await using var tester = CreateTester(
            new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero),
            sp => new ProbeWorker(
                sp.GetRequiredService<WorkerContext>(),
                CronSchedule.Parse("0 0 30 2 *"),
                () => { }));

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => tester.RunIterationAsync<ProbeWorker>());
        Assert.Contains("no next occurrence", exception.Message, StringComparison.Ordinal);
    }

    private static WorkerAppTester CreateTester(
        DateTimeOffset now,
        Func<IServiceProvider, ProbeWorker> create,
        RecordingObserver? observer = null,
        TimerProbe? timers = null)
    {
        WorkerAppTesterBuilder? builder = null;
        builder = WorkerAppTester.Create<ScheduledWorkerTests>()
            .ConfigureServices(services =>
            {
                if (timers is not null)
                {
                    services.RemoveAll<TimeProvider>();
                    services.AddSingleton<TimeProvider>(new TimerProbeTimeProvider(builder!.Time, timers));
                }

                services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(2));
                if (observer is not null)
                {
                    services.RemoveAll<IWorkerIterationObserver>();
                    services.AddSingleton<IWorkerIterationObserver>(observer);
                    services.RemoveAll<WorkerContext>();
                    services.AddSingleton(sp => new WorkerContext(
                        sp.GetRequiredService<IServiceScopeFactory>(),
                        sp.GetRequiredService<IWorkerHeartbeat>(),
                        observer,
                        sp.GetRequiredService<ILoggerFactory>(),
                        time: sp.GetRequiredService<TimeProvider>()));
                }

                services.AddSingleton<IHostedService>(create);
            });
        builder.Time.SetUtcNow(now);
        return builder.Build();
    }

    /// <summary>
    /// Records the due time of every timer created on the fake clock, so a test advances the clock only after the
    /// worker has registered the wait it expects. Other host services (for example the file log flush) also create
    /// timers, so the probe matches on the due time rather than on a count.
    /// </summary>
    private sealed class TimerProbe
    {
        private readonly object _gate = new();
        private readonly List<TimeSpan> _dueTimes = [];

        public void OnCreated(TimeSpan dueTime)
        {
            lock (_gate)
            {
                _dueTimes.Add(dueTime);
            }
        }

        public Task WaitForTimerAsync(TimeSpan dueTime) => WaitUntil(() =>
        {
            lock (_gate)
            {
                return _dueTimes.Contains(dueTime);
            }
        });
    }

    /// <summary>Delegates to the tester's FakeTimeProvider and reports every CreateTimer call.</summary>
    private sealed class TimerProbeTimeProvider : TimeProvider
    {
        private readonly TimeProvider _inner;
        private readonly TimerProbe _probe;

        public TimerProbeTimeProvider(TimeProvider inner, TimerProbe probe)
        {
            _inner = inner;
            _probe = probe;
        }

        public override TimeZoneInfo LocalTimeZone => _inner.LocalTimeZone;

        public override long TimestampFrequency => _inner.TimestampFrequency;

        public override DateTimeOffset GetUtcNow() => _inner.GetUtcNow();

        public override long GetTimestamp() => _inner.GetTimestamp();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = _inner.CreateTimer(callback, state, dueTime, period);
            _probe.OnCreated(dueTime);
            return timer;
        }
    }

    private static async Task WaitUntil(Func<bool> ready)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (!ready())
        {
            await Task.Delay(20, timeout.Token);
        }
    }

    private sealed class ProbeWorker : ScheduledWorker
    {
        private readonly CronSchedule _schedule;
        private readonly Action _tick;
        private readonly bool _enabled;
        private readonly bool _runOnStartup;

        public ProbeWorker(
            WorkerContext context,
            CronSchedule schedule,
            Action tick,
            bool enabled = true,
            bool runOnStartup = false)
            : base(context)
        {
            _schedule = schedule;
            _tick = tick;
            _enabled = enabled;
            _runOnStartup = runOnStartup;
        }

        protected override string WorkerName => "probe";

        protected override CronSchedule Schedule => _schedule;

        protected override bool IsEnabled => _enabled;

        protected override bool RunOnStartup => _runOnStartup;

        protected override Task<int> RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken)
        {
            _tick();
            return Task.FromResult(1);
        }
    }

    private sealed class ScopeWorker : ScheduledWorker
    {
        public ScopeWorker(WorkerContext context)
            : base(context)
        {
        }

        protected override string WorkerName => "scope";

        protected override CronSchedule Schedule => CronSchedule.Parse("0 3 * * *");

        protected override Task<int> RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken)
        {
            _ = services.GetRequiredService<ScopedMarker>();
            return Task.FromResult(1);
        }
    }

    private sealed class ScopedMarker;

    private sealed class RecordingObserver : IWorkerIterationObserver
    {
        public List<string> Events { get; } = [];

        public void IterationStarting(string workerName) => Events.Add("starting:" + workerName);

        public void IterationSucceeded(string workerName, TimeSpan duration, int itemCount) =>
            Events.Add($"succeeded:{workerName}:{itemCount}");

        public void IterationFailed(string workerName, TimeSpan duration, Exception exception) =>
            Events.Add("failed:" + workerName);

        public void IterationAbandoned(string workerName) => Events.Add("abandoned:" + workerName);
    }
}
