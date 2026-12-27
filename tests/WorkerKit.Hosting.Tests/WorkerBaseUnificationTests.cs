using System.Collections.Concurrent;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WorkerKit.Abstractions.Instances;
using WorkerKit.Abstractions.Options;
using WorkerKit.Abstractions.Pipeline;
using WorkerKit.Abstractions.Queues;
using WorkerKit.Abstractions.Workers;
using WorkerKit.Hosting.DependencyInjection;
using WorkerKit.Hosting.Health;
using WorkerKit.Hosting.Ipc;
using WorkerKit.Hosting.Pipeline;
using WorkerKit.Hosting.Queues;
using WorkerKit.Hosting.Workers;

namespace WorkerKit.Hosting.Tests;

public sealed class WorkerBaseUnificationTests
{
    [Fact]
    public async Task Configured_multi_instance_PeriodicWorker_runs_reports_status_and_supports_IWorkerController_and_IPC()
    {
        var tempDir = CreateTempDir("wk-base-periodic-");
        try
        {
            var config = new Dictionary<string, string?>
            {
                ["Workers:Instances:poll-a:Type"] = "test-periodic",
                ["Workers:Instances:poll-a:IntervalMs"] = "50",
                ["Workers:Instances:poll-b:Type"] = "test-periodic",
                ["Workers:Instances:poll-b:IntervalMs"] = "60000", // long sleep to verify pause/restart wake immediately
            };

            var instances = new ConcurrentDictionary<string, ConfigurablePeriodicWorker>(StringComparer.OrdinalIgnoreCase);

            var builder = Host.CreateApplicationBuilder();
            builder.Configuration.AddInMemoryCollection(config);
            builder.Services.AddSingleton<IInstanceContext>(new TempInstanceContext(tempDir));
            builder.Services.AddSingleton(WorkerKit.Abstractions.Identity.WorkerAppIdentity.FromAssembly(typeof(WorkerBaseUnificationTests).Assembly));
            builder.Services.AddWorkerKitInfrastructure(builder.Configuration, httpHealthListener: false);
            builder.Services.Configure<IpcOptions>(o => o.Enabled = true);
            builder.Services.AddConfiguredWorkers(builder.Configuration, types =>
            {
                types.Add(
                    "test-periodic",
                    ctx =>
                    {
                        var intervalMs = int.TryParse(ctx.Configuration["IntervalMs"], out var ms) ? ms : 100;
                        var worker = new ConfigurablePeriodicWorker(
                            ctx.Services.GetRequiredService<WorkerContext>(),
                            ctx.Name,
                            TimeSpan.FromMilliseconds(intervalMs));
                        instances[ctx.Name] = worker;
                        return worker;
                    },
                    validate: _ => []);
            });

            using var host = builder.Build();
            var statusRegistry = host.Services.GetRequiredService<IWorkerStatusRegistry>();
            var controller = host.Services.GetRequiredService<IWorkerController>();
            var ipcClient = host.Services.GetRequiredService<IpcClient>();
            var statusReader = host.Services.GetRequiredService<IWorkerStatusReader>();

            await host.StartAsync();

            var pollA = instances["poll-a"];
            var pollB = instances["poll-b"];
            await pollA.WaitForIterationsAsync(2);
            await pollB.WaitForIterationsAsync(1);

            Assert.Contains("poll-a", controller.ControllableWorkers);
            Assert.Contains("poll-b", controller.ControllableWorkers);

            // Live IPC status read shows both PeriodicWorker instances with distinct names and configured Type
            var readResult = await statusReader.ReadAsync();
            Assert.Equal(WorkerStatusReadKind.Fresh, readResult.Kind);
            var snapA = Assert.Single(readResult.Document!.Workers, w => w.Name == "poll-a");
            var snapB = Assert.Single(readResult.Document!.Workers, w => w.Name == "poll-b");
            Assert.Equal("Periodic", snapA.Kind);
            Assert.Equal("test-periodic", snapA.Type);
            Assert.Equal("Periodic", snapB.Kind);
            Assert.Equal("test-periodic", snapB.Type);

            // Pause poll-b while it is sleeping for 60s -> wakes immediately and enters Paused
            var pauseB = await ipcClient.ControlAsync("poll-b", WorkerControlAction.Pause);
            Assert.NotNull(pauseB);
            Assert.Equal(WorkerControlOutcome.Applied, pauseB!.Outcome);
            Assert.Equal(WorkerState.Paused, pauseB.State);
            Assert.True(pollB.PausedHookCalled);

            // Resume poll-b via IPC
            var resumeB = await ipcClient.ControlAsync("poll-b", WorkerControlAction.Resume);
            Assert.NotNull(resumeB);
            Assert.Equal(WorkerControlOutcome.Applied, resumeB!.Outcome);
            await pollB.WaitForResumedAsync();
            Assert.True(pollB.ResumedHookCalled);

            // Restart poll-b while sleeping for 60s -> wakes immediately and runs a new iteration
            var beforeRestart = pollB.IterationCount;
            var restartB = await ipcClient.ControlAsync("poll-b", WorkerControlAction.Restart);
            Assert.NotNull(restartB);
            Assert.Equal(WorkerControlOutcome.Applied, restartB!.Outcome);
            await pollB.WaitForIterationsAsync(beforeRestart + 1);

            // Stop poll-a without stopping host; poll-b remains active
            var stopA = await controller.StopAsync("poll-a");
            Assert.Equal(WorkerControlOutcome.Applied, stopA.Outcome);
            Assert.Equal(WorkerState.Stopped, stopA.State);
            Assert.True(statusRegistry.TryGet("poll-a", out var stoppedSnap));
            Assert.Equal(WorkerState.Stopped, stoppedSnap!.State);

            // Start poll-a again
            var beforeStart = pollA.IterationCount;
            var startA = await controller.StartAsync("poll-a");
            Assert.Equal(WorkerControlOutcome.Applied, startA.Outcome);
            Assert.Equal(WorkerState.Running, startA.State);
            await pollA.WaitForIterationsAsync(beforeStart + 1);

            await host.StopAsync();
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task Configured_multi_instance_ScheduledWorker_supports_runtime_control()
    {
        var tempDir = CreateTempDir("wk-base-sched-");
        try
        {
            var config = new Dictionary<string, string?>
            {
                ["Workers:Instances:cron-a:Type"] = "test-scheduled",
                ["Workers:Instances:cron-a:Cron"] = "0 0 1 1 *", // yearly -> sleeps until woken
                ["Workers:Instances:cron-b:Type"] = "test-scheduled",
                ["Workers:Instances:cron-b:Cron"] = "0 0 1 1 *",
            };

            var instances = new ConcurrentDictionary<string, ConfigurableScheduledWorker>(StringComparer.OrdinalIgnoreCase);

            var builder = Host.CreateApplicationBuilder();
            builder.Configuration.AddInMemoryCollection(config);
            builder.Services.AddSingleton<IInstanceContext>(new TempInstanceContext(tempDir));
            builder.Services.AddSingleton(WorkerKit.Abstractions.Identity.WorkerAppIdentity.FromAssembly(typeof(WorkerBaseUnificationTests).Assembly));
            builder.Services.AddWorkerKitInfrastructure(builder.Configuration, httpHealthListener: false);
            builder.Services.Configure<IpcOptions>(o => o.Enabled = false);
            builder.Services.AddConfiguredWorkers(builder.Configuration, types =>
            {
                types.Add(
                    "test-scheduled",
                    ctx =>
                    {
                        var cron = ctx.Configuration["Cron"] ?? "0 0 1 1 *";
                        var worker = new ConfigurableScheduledWorker(
                            ctx.Services.GetRequiredService<WorkerContext>(),
                            ctx.Name,
                            CronSchedule.Parse(cron));
                        instances[ctx.Name] = worker;
                        return worker;
                    },
                    validate: _ => []);
            });

            using var host = builder.Build();
            var statusRegistry = host.Services.GetRequiredService<IWorkerStatusRegistry>();
            var controller = host.Services.GetRequiredService<IWorkerController>();

            await host.StartAsync();

            var cronA = instances["cron-a"];
            var cronB = instances["cron-b"];
            await cronA.WaitForIterationsAsync(1);
            await cronB.WaitForIterationsAsync(1);

            Assert.True(statusRegistry.TryGet("cron-a", out var snapA));
            Assert.Equal(WorkerKind.Scheduled, snapA!.Kind);
            Assert.Equal("test-scheduled", snapA.Type);

            // Pause while waiting on yearly cron -> immediate Paused
            var paused = await controller.PauseAsync("cron-a");
            Assert.Equal(WorkerControlOutcome.Applied, paused.Outcome);
            Assert.Equal(WorkerState.Paused, paused.State);

            var resumed = await controller.ResumeAsync("cron-a");
            Assert.Equal(WorkerControlOutcome.Applied, resumed.Outcome);
            await cronA.WaitForResumedAsync();

            // Restart -> runs RunOnStartup again immediately
            var restarted = await controller.RestartAsync("cron-a");
            Assert.Equal(WorkerControlOutcome.Applied, restarted.Outcome);
            await cronA.WaitForIterationsAsync(2);

            // Stop & Start
            var stopped = await controller.StopAsync("cron-b");
            Assert.Equal(WorkerControlOutcome.Applied, stopped.Outcome);
            Assert.Equal(WorkerState.Stopped, stopped.State);

            var started = await controller.StartAsync("cron-b");
            Assert.Equal(WorkerControlOutcome.Applied, started.Outcome);
            await cronB.WaitForIterationsAsync(2);

            await host.StopAsync();
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task Configured_multi_instance_QueueWorker_supports_control_and_two_phase_shutdown_drain()
    {
        var tempDir = CreateTempDir("wk-base-queue-");
        try
        {
            var config = new Dictionary<string, string?>
            {
                ["Workers:Instances:producer:Type"] = "test-input",
                ["Workers:Instances:producer:ShutdownPhase"] = "Input",
                ["Workers:Instances:drain-1:Type"] = "test-queue",
                ["Workers:Instances:drain-1:ShutdownPhase"] = "Output",
                ["Workers:Instances:drain-2:Type"] = "test-queue",
                ["Workers:Instances:drain-2:ShutdownPhase"] = "Output",
            };

            var queue = new InMemoryWorkQueue<string>(TimeProvider.System, "test-queue");
            var processed = new ConcurrentBag<string>();
            var events = new ConcurrentQueue<string>();

            var builder = Host.CreateApplicationBuilder();
            builder.Configuration.AddInMemoryCollection(config);
            builder.Services.AddSingleton<IInstanceContext>(new TempInstanceContext(tempDir));
            builder.Services.AddSingleton(WorkerKit.Abstractions.Identity.WorkerAppIdentity.FromAssembly(typeof(WorkerBaseUnificationTests).Assembly));
            builder.Services.AddWorkerKitInfrastructure(builder.Configuration, httpHealthListener: false);
            builder.Services.Configure<IpcOptions>(o => o.Enabled = false);
            builder.Services.AddSingleton<IWorkQueue<string>>(queue);
            builder.Services.AddScoped<IWorkItemHandler<string>>(_ => new RecordingItemHandler(processed));
            builder.Services.AddOptions<QueueWorkerOptions>("drain-1").Configure(o =>
            {
                o.Enabled = true;
                o.MinIdleDelay = TimeSpan.FromMilliseconds(20);
                o.MaxIdleDelay = TimeSpan.FromMilliseconds(50);
            });
            builder.Services.AddOptions<QueueWorkerOptions>("drain-2").Configure(o =>
            {
                o.Enabled = true;
                o.MinIdleDelay = TimeSpan.FromMilliseconds(20);
                o.MaxIdleDelay = TimeSpan.FromMilliseconds(50);
            });
            builder.Services.AddWorkerPipelineShutdown(builder.Configuration);
            builder.Services.AddSingleton<IWorkQueue<string>>(queue);
            builder.Services.AddConfiguredWorkers(builder.Configuration, types =>
            {
                types.Add(
                    "test-input",
                    ctx => new RecordingInputWorker(
                        ctx.Services.GetRequiredService<WorkerContext>(),
                        ctx.Name,
                        queue,
                        events),
                    validate: _ => []);
                types.Add(
                    "test-queue",
                    ctx => new ConfigurableQueueWorker(
                        ctx.Services.GetRequiredService<WorkerContext>(),
                        ctx.Name,
                        ctx.Services.GetRequiredService<IWorkQueue<string>>(),
                        ctx.Services.GetRequiredService<IOptionsMonitor<QueueWorkerOptions>>(),
                        events),
                    validate: _ => []);
            });

            using var host = builder.Build();
            var coordinator = host.Services.GetRequiredService<WorkerShutdownCoordinator>();
            coordinator.RegisterQueue(queue);

            var statusRegistry = host.Services.GetRequiredService<IWorkerStatusRegistry>();
            var controller = host.Services.GetRequiredService<IWorkerController>();

            await host.StartAsync();

            // Enqueue items and verify both QueueWorker instances report WorkerKind.Queue and process items
            for (var i = 0; i < 6; i++)
            {
                await queue.EnqueueAsync($"item-{i}");
            }

            await WaitUntilAsync(() => processed.Count >= 6, TimeSpan.FromSeconds(5));

            Assert.True(statusRegistry.TryGet("drain-1", out var qSnap1));
            Assert.Equal(WorkerKind.Queue, qSnap1!.Kind);
            Assert.True(statusRegistry.TryGet("drain-2", out var qSnap2));
            Assert.Equal(WorkerKind.Queue, qSnap2!.Kind);

            // Runtime control on QueueWorker: pause, resume, stop, start
            var paused = await controller.PauseAsync("drain-1");
            Assert.Equal(WorkerControlOutcome.Applied, paused.Outcome);
            Assert.Equal(WorkerState.Paused, paused.State);

            var resumed = await controller.ResumeAsync("drain-1");
            Assert.Equal(WorkerControlOutcome.Applied, resumed.Outcome);

            var stopped = await controller.StopAsync("drain-2");
            Assert.Equal(WorkerControlOutcome.Applied, stopped.Outcome);
            Assert.Equal(WorkerState.Stopped, stopped.State);

            var started = await controller.StartAsync("drain-2");
            Assert.Equal(WorkerControlOutcome.Applied, started.Outcome);

            // Two-phase shutdown: input enqueues final item on stopping, output drains it before stopping
            await host.StopAsync();

            Assert.Contains("final-on-stop", processed);
            var eventList = events.ToList();
            var inputStoppedIdx = eventList.IndexOf("input-stopped");
            var outputStoppedIdx = eventList.FindIndex(e => e.StartsWith("output-stopped:", StringComparison.Ordinal));
            Assert.True(inputStoppedIdx >= 0, "Expected input-stopped event");
            Assert.True(outputStoppedIdx > inputStoppedIdx, $"Expected output to stop after input. Events: {string.Join(", ", eventList)}");
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task HeartbeatHealthCheck_does_not_fail_for_Paused_or_Stopped_PeriodicWorker_and_refreshes_on_Resume_and_Start()
    {
        var tempDir = CreateTempDir("wk-base-hb-");
        try
        {
            var fakeTime = new ControllableTimeProvider(new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero));
            var builder = Host.CreateApplicationBuilder();
            builder.Services.AddSingleton<IInstanceContext>(new TempInstanceContext(tempDir));
            builder.Services.AddSingleton(WorkerKit.Abstractions.Identity.WorkerAppIdentity.FromAssembly(typeof(WorkerBaseUnificationTests).Assembly));
            builder.Services.AddWorkerKitInfrastructure(builder.Configuration, httpHealthListener: false);
            builder.Services.AddSingleton<TimeProvider>(fakeTime);
            builder.Services.Configure<IpcOptions>(o => o.Enabled = false);
            builder.Services.AddSingleton(sp => new ConfigurablePeriodicWorker(
                sp.GetRequiredService<WorkerContext>(),
                "hb-worker",
                TimeSpan.FromSeconds(10)));
            builder.Services.AddHostedService(sp => sp.GetRequiredService<ConfigurablePeriodicWorker>());

            using var host = builder.Build();
            var worker = host.Services.GetRequiredService<ConfigurablePeriodicWorker>();
            var controller = host.Services.GetRequiredService<IWorkerController>();
            var heartbeat = host.Services.GetRequiredService<IWorkerHeartbeat>();
            var statusRegistry = host.Services.GetRequiredService<IWorkerStatusRegistry>();

            var hbCheck = new WorkerHeartbeatHealthCheck(heartbeat, fakeTime, statusRegistry);
            var statusCheck = new WorkerStatusHealthCheck(statusRegistry);

            await host.StartAsync();
            await worker.WaitForIterationsAsync(1);

            // Initially healthy
            var initialHb = await hbCheck.CheckHealthAsync(new HealthCheckContext());
            Assert.Equal(HealthStatus.Healthy, initialHb.Status);

            // Pause worker, then advance clock way past heartbeat grace (10 hours)
            var pauseRes = await controller.PauseAsync("hb-worker");
            Assert.Equal(WorkerControlOutcome.Applied, pauseRes.Outcome);

            fakeTime.Advance(TimeSpan.FromHours(10));

            // Heartbeat check must stay Healthy (no false stale-heartbeat Unhealthy alert)
            var pausedHb = await hbCheck.CheckHealthAsync(new HealthCheckContext());
            Assert.Equal(HealthStatus.Healthy, pausedHb.Status);

            // Status check reports Paused as Degraded
            var pausedStatus = await statusCheck.CheckHealthAsync(new HealthCheckContext());
            Assert.Equal(HealthStatus.Degraded, pausedStatus.Status);

            // Resume worker -> heartbeat grace is refreshed at current fakeTime, so still Healthy immediately!
            var resumeRes = await controller.ResumeAsync("hb-worker");
            Assert.Equal(WorkerControlOutcome.Applied, resumeRes.Outcome);
            await worker.WaitForResumedAsync();

            var resumedHb = await hbCheck.CheckHealthAsync(new HealthCheckContext());
            Assert.Equal(HealthStatus.Healthy, resumedHb.Status);

            // Stop worker, advance clock 10 hours -> heartbeat check stays Healthy
            var stopRes = await controller.StopAsync("hb-worker");
            Assert.Equal(WorkerControlOutcome.Applied, stopRes.Outcome);

            fakeTime.Advance(TimeSpan.FromHours(10));

            var stoppedHb = await hbCheck.CheckHealthAsync(new HealthCheckContext());
            Assert.Equal(HealthStatus.Healthy, stoppedHb.Status);

            // Start worker again -> heartbeat grace refreshed, Healthy immediately
            var startRes = await controller.StartAsync("hb-worker");
            Assert.Equal(WorkerControlOutcome.Applied, startRes.Outcome);

            var restartedHb = await hbCheck.CheckHealthAsync(new HealthCheckContext());
            Assert.Equal(HealthStatus.Healthy, restartedHb.Status);

            await host.StopAsync();
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task NonContinuousWorker_with_Restart_or_Watchdog_config_logs_warning_and_runs_cleanly()
    {
        var tempDir = CreateTempDir("wk-base-warn-");
        try
        {
            var config = new Dictionary<string, string?>
            {
                ["Workers:Instances:poll-warn:Type"] = "test-periodic",
                ["Workers:Instances:poll-warn:Restart:MaxRestarts"] = "5",
                ["Workers:Instances:poll-warn:Watchdog:InactivityTimeout"] = "00:01:00",
            };

            var logSink = new CapturingLoggerProvider();
            ConfigurablePeriodicWorker? created = null;

            var builder = Host.CreateApplicationBuilder();
            builder.Configuration.AddInMemoryCollection(config);
            builder.Logging.AddProvider(logSink);
            builder.Services.AddSingleton<IInstanceContext>(new TempInstanceContext(tempDir));
            builder.Services.AddSingleton(WorkerKit.Abstractions.Identity.WorkerAppIdentity.FromAssembly(typeof(WorkerBaseUnificationTests).Assembly));
            builder.Services.AddWorkerKitInfrastructure(builder.Configuration, httpHealthListener: false);
            builder.Services.Configure<IpcOptions>(o => o.Enabled = false);
            builder.Services.AddConfiguredWorkers(builder.Configuration, types =>
            {
                types.Add(
                    "test-periodic",
                    ctx =>
                    {
                        created = new ConfigurablePeriodicWorker(
                            ctx.Services.GetRequiredService<WorkerContext>(),
                            ctx.Name,
                            TimeSpan.FromMilliseconds(50));
                        return created;
                    },
                    validate: _ => []);
            });

            using var host = builder.Build();
            await host.StartAsync();

            Assert.NotNull(created);
            await created!.WaitForIterationsAsync(1);
            Assert.Contains(
                logSink.Warnings,
                m => m.Contains("poll-warn", StringComparison.Ordinal)
                    && m.Contains("Restart/Watchdog", StringComparison.Ordinal));

            await host.StopAsync();
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public void ConfiguredWorkersValidator_validates_ShutdownPhase_values()
    {
        var registry = new WorkerTypeRegistry();
        registry.Add("periodic", ctx => new ConfigurablePeriodicWorker(
            ctx.Services.GetRequiredService<WorkerContext>(),
            ctx.Name,
            TimeSpan.FromSeconds(1)));

        var validConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Workers:Instances:w1:Type"] = "periodic",
                ["Workers:Instances:w1:ShutdownPhase"] = "Output",
            })
            .Build();

        var validOpts = new ConfiguredWorkersOptions();
        ConfiguredWorkersOptionsBinding.Bind(validOpts, validConfig.GetSection("Workers:Instances"), "Workers:Instances");
        var validator = new Validation.ConfiguredWorkersValidator(validConfig, registry);
        Assert.True(validator.Validate(null, validOpts).Succeeded);
        Assert.Equal(WorkerPipelinePhase.Output, validOpts.Instances["w1"].ShutdownPhase);

        var invalidConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Workers:Instances:w1:Type"] = "periodic",
                ["Workers:Instances:w1:ShutdownPhase"] = "BogusPhase",
            })
            .Build();

        var invalidOpts = new ConfiguredWorkersOptions();
        ConfiguredWorkersOptionsBinding.Bind(invalidOpts, invalidConfig.GetSection("Workers:Instances"), "Workers:Instances");
        var invalidValidator = new Validation.ConfiguredWorkersValidator(invalidConfig, registry);
        var result = invalidValidator.Validate(null, invalidOpts);
        Assert.True(result.Failed);
        Assert.Contains(result.Failures!, f => f.Contains("ShutdownPhase", StringComparison.Ordinal));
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
            // Best-effort temp cleanup.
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

            await Task.Delay(25);
        }

        Assert.True(predicate(), "Timed out waiting for condition.");
    }

    private sealed class ConfigurablePeriodicWorker : PeriodicWorker
    {
        private readonly string _name;
        private readonly TimeSpan _interval;
        private int _iterations;
        private readonly SemaphoreSlim _resumedSignal = new(0);

        public ConfigurablePeriodicWorker(WorkerContext context, string name, TimeSpan interval)
            : base(context)
        {
            _name = name;
            _interval = interval;
        }

        public int IterationCount => Volatile.Read(ref _iterations);

        public bool PausedHookCalled { get; private set; }

        public bool ResumedHookCalled { get; private set; }

        protected override string WorkerName => _name;

        protected override TimeSpan Interval => _interval;

        protected override ValueTask OnPausedAsync(CancellationToken cancellationToken)
        {
            PausedHookCalled = true;
            return ValueTask.CompletedTask;
        }

        protected override ValueTask OnResumedAsync(CancellationToken cancellationToken)
        {
            ResumedHookCalled = true;
            _resumedSignal.Release();
            return ValueTask.CompletedTask;
        }

        protected override Task<int> RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _iterations);
            return Task.FromResult(1);
        }

        public Task WaitForIterationsAsync(int expected) =>
            WaitUntilAsync(() => Volatile.Read(ref _iterations) >= expected, TimeSpan.FromSeconds(5));

        public Task WaitForResumedAsync() => _resumedSignal.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private sealed class ConfigurableScheduledWorker : ScheduledWorker
    {
        private readonly string _name;
        private readonly CronSchedule _schedule;
        private int _iterations;
        private readonly SemaphoreSlim _resumedSignal = new(0);

        public ConfigurableScheduledWorker(WorkerContext context, string name, CronSchedule schedule)
            : base(context)
        {
            _name = name;
            _schedule = schedule;
        }

        protected override string WorkerName => _name;

        protected override CronSchedule Schedule => _schedule;

        protected override bool RunOnStartup => true;

        protected override ValueTask OnResumedAsync(CancellationToken cancellationToken)
        {
            _resumedSignal.Release();
            return ValueTask.CompletedTask;
        }

        protected override Task<int> RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _iterations);
            return Task.FromResult(1);
        }

        public Task WaitForIterationsAsync(int expected) =>
            WaitUntilAsync(() => Volatile.Read(ref _iterations) >= expected, TimeSpan.FromSeconds(5));

        public Task WaitForResumedAsync() => _resumedSignal.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private sealed class RecordingInputWorker : ContinuousWorker
    {
        private readonly IWorkQueueWriter<string> _queue;
        private readonly ConcurrentQueue<string> _events;

        public RecordingInputWorker(
            WorkerContext context,
            string name,
            IWorkQueueWriter<string> queue,
            ConcurrentQueue<string> events)
            : base(context, name)
        {
            _queue = queue;
            _events = events;
        }

        protected override async Task RunAsync(CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
        }

        protected override async Task OnStoppingAsync(CancellationToken cancellationToken)
        {
            await _queue.EnqueueAsync("final-on-stop", cancellationToken: CancellationToken.None);
            _events.Enqueue("input-stopped");
        }
    }

    private sealed class ConfigurableQueueWorker : QueueWorker<string>
    {
        private readonly string _name;
        private readonly ConcurrentQueue<string> _events;

        public ConfigurableQueueWorker(
            WorkerContext context,
            string name,
            IWorkQueue<string> queue,
            IOptionsMonitor<QueueWorkerOptions> options,
            ConcurrentQueue<string> events)
            : base(context, queue, options)
        {
            _name = name;
            _events = events;
        }

        protected override string WorkerName => _name;

        public override async Task StopAsync(CancellationToken cancellationToken)
        {
            await base.StopAsync(cancellationToken);
            _events.Enqueue("output-stopped:" + _name);
        }
    }

    private sealed class RecordingItemHandler(ConcurrentBag<string> processed) : IWorkItemHandler<string>
    {
        public Task HandleAsync(WorkItem<string> item, CancellationToken cancellationToken)
        {
            processed.Add(item.Payload);
            return Task.CompletedTask;
        }
    }

    private sealed class ControllableTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta) => _now += delta;
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public ConcurrentBag<string> Warnings { get; } = [];

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(Warnings);

        public void Dispose()
        {
        }

        private sealed class CapturingLogger(ConcurrentBag<string> warnings) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (logLevel >= LogLevel.Warning)
                {
                    warnings.Add(formatter(state, exception));
                }
            }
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
}
