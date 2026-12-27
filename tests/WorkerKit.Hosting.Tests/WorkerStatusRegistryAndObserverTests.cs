using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using WorkerKit.Abstractions.Security;
using WorkerKit.Abstractions.Workers;
using WorkerKit.Hosting.Health;
using WorkerKit.Hosting.Workers;

namespace WorkerKit.Hosting.Tests;

public sealed class WorkerStatusRegistryAndObserverTests
{
    [Fact]
    public async Task Registry_redacts_errors_reasons_and_details_and_isolates_slow_or_throwing_observers()
    {
        const string secret = "tok_live_99999";
        var redactor = new StubRedactor(secret);
        var received = new TaskCompletionSource<WorkerStateChangedEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        var healthyObserver = new CallbackObserver(e =>
        {
            if (e.CurrentState == WorkerState.Faulted)
            {
                received.TrySetResult(e);
            }

            return ValueTask.CompletedTask;
        });
        var throwingObserver = new CallbackObserver(_ => throw new InvalidOperationException("observer crashed"));

        await using var registry = new WorkerStatusRegistry(
            TimeProvider.System,
            redactor,
            [throwingObserver, healthyObserver],
            NullLogger<WorkerStatusRegistry>.Instance);

        registry.Register("w1", WorkerKind.Continuous, "tcp");
        registry.SetDetail("w1", "endpoint", $"https://user:{secret}@host");
        registry.ReportFailure("w1", new InvalidOperationException($"Auth failed for {secret}"));
        registry.SetState("w1", WorkerState.Faulted, $"Failed with {secret}");

        Assert.True(registry.TryGet("w1", out var snap));
        Assert.DoesNotContain(secret, snap.LastError ?? "", StringComparison.Ordinal);
        Assert.DoesNotContain(secret, snap.Details["endpoint"], StringComparison.Ordinal);

        // Removing a detail with null works
        registry.SetDetail("w1", "endpoint", null);
        Assert.True(registry.TryGet("w1", out var snap2));
        Assert.False(snap2.Details.ContainsKey("endpoint"));

        var evt = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.DoesNotContain(secret, evt.Reason ?? "", StringComparison.Ordinal);
        Assert.DoesNotContain(secret, evt.Error ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public async Task PeriodicWorker_and_ScheduledWorker_report_status_additively_without_breaking_heartbeat()
    {
        var sp = new ServiceCollection().BuildServiceProvider();
        var heartbeat = new RecordingHeartbeat();
        await using var registry = new WorkerStatusRegistry(TimeProvider.System);
        var context = new WorkerContext(
            sp.GetRequiredService<IServiceScopeFactory>(),
            heartbeat,
            new NoOpWorkerIterationObserver(),
            NullLoggerFactory.Instance,
            telemetry: null,
            time: TimeProvider.System,
            status: registry);

        var periodic = new TestPeriodicWorker(context, shouldFail: true);
        var failResult = await periodic.RunIterationAsync();
        Assert.Equal(WorkerIterationStatus.Failed, failResult.Status);
        Assert.Equal(1, heartbeat.Failures);
        Assert.True(registry.TryGet("test-periodic", out var pSnap));
        Assert.Equal(WorkerKind.Periodic, pSnap.Kind);
        Assert.Equal(WorkerState.Degraded, pSnap.State);
        Assert.Equal(1, pSnap.ConsecutiveFailures);

        periodic.ShouldFail = false;
        var okResult = await periodic.RunIterationAsync();
        Assert.Equal(WorkerIterationStatus.Succeeded, okResult.Status);
        Assert.Equal(1, heartbeat.Successes);
        Assert.True(registry.TryGet("test-periodic", out pSnap));
        Assert.Equal(WorkerState.Running, pSnap.State);
        Assert.Equal(0, pSnap.ConsecutiveFailures);

        var scheduled = new TestScheduledWorker(context);
        var sResult = await scheduled.RunIterationAsync();
        Assert.Equal(WorkerIterationStatus.Succeeded, sResult.Status);
        Assert.True(registry.TryGet("test-scheduled", out var sSnap));
        Assert.Equal(WorkerKind.Scheduled, sSnap.Kind);
        Assert.Equal(WorkerState.Running, sSnap.State);
    }

    private sealed class TestPeriodicWorker(WorkerContext context, bool shouldFail) : PeriodicWorker(context)
    {
        public bool ShouldFail { get; set; } = shouldFail;
        protected override string WorkerName => "test-periodic";
        protected override TimeSpan Interval => TimeSpan.FromMinutes(1);
        protected override Task<int> RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken)
        {
            if (ShouldFail) throw new InvalidOperationException("transient");
            return Task.FromResult(1);
        }
    }

    private sealed class TestScheduledWorker(WorkerContext context) : ScheduledWorker(context)
    {
        protected override string WorkerName => "test-scheduled";
        protected override CronSchedule Schedule => CronSchedule.Parse("*/5 * * * *");
        protected override Task<int> RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken)
            => Task.FromResult(2);
    }

    private sealed class CallbackObserver(Func<WorkerStateChangedEvent, ValueTask> callback) : IWorkerStateObserver
    {
        public ValueTask OnStateChangedAsync(WorkerStateChangedEvent change, CancellationToken cancellationToken)
            => callback(change);
    }

    private sealed class StubRedactor(string secret) : IRedactor
    {
        public string Redact(string? text) => text is null ? "" : text.Replace(secret, "***", StringComparison.Ordinal);
        public void MarkKey(string key) { }
        public void MarkValue(string value) { }
        public bool IsSecretKey(string key) => false;
        public string Mask(string? value) => "***";
    }

    private sealed class RecordingHeartbeat : IWorkerHeartbeat
    {
        public int Successes { get; private set; }
        public int Failures { get; private set; }
        public void Register(string workerName, TimeSpan interval) { }
        public void Success(string workerName) => Successes++;
        public void Failure(string workerName, Exception exception) => Failures++;
        public IReadOnlyList<WorkerHeartbeatSnapshot> Snapshot() => [];
    }
}
