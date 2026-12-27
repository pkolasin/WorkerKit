using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using WorkerKit.Abstractions.Instances;
using WorkerKit.Abstractions.Workers;
using WorkerKit.Hosting.Cli;
using WorkerKit.Hosting.Cli.Handlers;
using WorkerKit.Hosting.DependencyInjection;
using WorkerKit.Hosting.Health;
using WorkerKit.Hosting.Ipc;
using WorkerKit.Hosting.Workers;

namespace WorkerKit.Hosting.Tests;

public sealed class WorkerControllerAndIpcTests
{
    [Fact]
    public async Task WorkerController_supports_pause_resume_restart_from_faulted_stop_and_start()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "wk-ctrl-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton<IInstanceContext>(new TempInstanceContext(tempDir));
        builder.Services.AddSingleton(WorkerKit.Abstractions.Identity.WorkerAppIdentity.FromAssembly(typeof(WorkerControllerAndIpcTests).Assembly));
        builder.Services.AddWorkerKitInfrastructure(builder.Configuration, httpHealthListener: false);
        builder.Services.Configure<IpcOptions>(o => o.Enabled = false);
        builder.Services.AddSingleton<ControllableProbeWorker>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<ControllableProbeWorker>());

        using var host = builder.Build();
        var controller = host.Services.GetRequiredService<IWorkerController>();
        var probe = host.Services.GetRequiredService<ControllableProbeWorker>();

        await host.StartAsync();
        await probe.WaitForRunCountAsync(1);
        Assert.Contains("probe", controller.ControllableWorkers);

        // Unknown worker -> NotFound
        var notFound = await controller.RestartAsync("missing");
        Assert.Equal(WorkerControlOutcome.NotFound, notFound.Outcome);
        Assert.False(notFound.Succeeded);

        // Non-controllable worker kind -> NotSupported
        var statusReporter = host.Services.GetRequiredService<IWorkerStatusReporter>();
        statusReporter.Register("periodic-1", WorkerKind.Periodic);
        statusReporter.SetState("periodic-1", WorkerState.Running);
        var notSupported = await controller.RestartAsync("periodic-1");
        Assert.Equal(WorkerControlOutcome.NotSupported, notSupported.Outcome);

        // Pause -> cooperative checkpoint -> Paused
        var paused = await controller.PauseAsync("probe");
        Assert.Equal(WorkerControlOutcome.Applied, paused.Outcome);
        Assert.Equal(WorkerState.Paused, paused.State);
        Assert.True(probe.PausedHookCalled);

        // Resume -> Running
        var resumed = await controller.ResumeAsync("probe");
        Assert.Equal(WorkerControlOutcome.Applied, resumed.Outcome);
        await probe.WaitForResumedAsync();
        Assert.True(probe.ResumedHookCalled);

        // Restart from Running
        var restarted = await controller.RestartAsync("probe");
        Assert.Equal(WorkerControlOutcome.Applied, restarted.Outcome);
        await probe.WaitForRunCountAsync(2);

        // Stop -> Stopped, then Start -> Running
        var stopped = await controller.StopAsync("probe");
        Assert.Equal(WorkerControlOutcome.Applied, stopped.Outcome);
        Assert.Equal(WorkerState.Stopped, stopped.State);

        var started = await controller.StartAsync("probe");
        Assert.Equal(WorkerControlOutcome.Applied, started.Outcome);
        await probe.WaitForRunCountAsync(3);

        // Fault permanently, then Restart from Faulted!
        probe.TriggerPermanentFault();
        await probe.WaitForStateAsync(WorkerState.Faulted);

        var restartedFromFaulted = await controller.RestartAsync("probe");
        Assert.Equal(WorkerControlOutcome.Applied, restartedFromFaulted.Outcome);
        await probe.WaitForRunCountAsync(4);

        await host.StopAsync();
        try { Directory.Delete(tempDir, recursive: true); } catch { }
    }

    [Fact]
    public async Task Local_IPC_serves_live_status_and_control_and_falls_back_to_workers_json_when_stopped()
    {
        // Keep path short so Unix domain socket stays well under 104 bytes.
        var tempDir = Path.Combine(Path.GetTempPath(), "wk-ipc-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        try
        {
            var instance = new TempInstanceContext(tempDir);
            var builder = Host.CreateApplicationBuilder();
            builder.Services.AddSingleton<IInstanceContext>(instance);
            builder.Services.AddSingleton(WorkerKit.Abstractions.Identity.WorkerAppIdentity.FromAssembly(typeof(WorkerControllerAndIpcTests).Assembly));
            builder.Services.AddWorkerKitInfrastructure(builder.Configuration, httpHealthListener: false);
            builder.Services.AddSingleton<ControllableProbeWorker>();
            builder.Services.AddHostedService(sp => sp.GetRequiredService<ControllableProbeWorker>());

            using var host = builder.Build();
            var probe = host.Services.GetRequiredService<ControllableProbeWorker>();
            var ipcClient = host.Services.GetRequiredService<IpcClient>();
            var statusReader = host.Services.GetRequiredService<IWorkerStatusReader>();

            await host.StartAsync();
            await probe.WaitForRunCountAsync(1);

            // Wait briefly for IPC server to bind
            WorkerStatusDocument? live = null;
            var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(5);
            while (live is null && DateTimeOffset.UtcNow < deadline)
            {
                live = await ipcClient.TryGetStatusAsync();
                if (live is null)
                {
                    await Task.Delay(25);
                }
            }

            Assert.NotNull(live);
            Assert.Contains(live!.Workers, w => w.Name == "probe" && w.State == "Running");

            // IpcWorkerStatusReader returns live data even when workers.json does not exist yet
            Assert.False(File.Exists(WorkerStatusFile.GetPath(instance)));
            var readLive = await statusReader.ReadAsync();
            Assert.Equal(WorkerStatusReadKind.Fresh, readLive.Kind);
            Assert.Equal(HealthExitCodes.Ok, readLive.ExitCode);

            // Control over IPC: pause -> resume -> restart
            var pauseRes = await ipcClient.ControlAsync("probe", WorkerControlAction.Pause);
            Assert.Equal(WorkerControlOutcome.Applied, pauseRes.Outcome);
            Assert.Equal(WorkerState.Paused, pauseRes.State);

            var resumeRes = await ipcClient.ControlAsync("probe", WorkerControlAction.Resume);
            Assert.Equal(WorkerControlOutcome.Applied, resumeRes.Outcome);

            var restartRes = await ipcClient.ControlAsync("probe", WorkerControlAction.Restart);
            Assert.Equal(WorkerControlOutcome.Applied, restartRes.Outcome);
            await probe.WaitForRunCountAsync(2);

            // CLI WorkersHandler exit codes: 0 for Applied, 1 for NotFound
            var handler = new WorkersHandler(new NullCommandOutput(), statusReader, ipcClient);
            Assert.Equal(0, await handler.ExecuteControlAsync("probe", WorkerControlAction.Restart));
            Assert.Equal(1, await handler.ExecuteControlAsync("does-not-exist", WorkerControlAction.Restart));

            // Write workers.json before stopping server to test fallback
            await WorkerStatusFile.WriteAsync(WorkerStatusFile.GetPath(instance), live, CancellationToken.None);

            await host.StopAsync();

            // After host stops, IPC is unavailable (exit code 2), and IpcWorkerStatusReader falls back to workers.json!
            Assert.Equal(2, await handler.ExecuteControlAsync("probe", WorkerControlAction.Restart));
            var readFallback = await statusReader.ReadAsync();
            Assert.Equal(WorkerStatusReadKind.Fresh, readFallback.Kind);
            Assert.NotNull(readFallback.Document);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private sealed class ControllableProbeWorker(WorkerContext context) : ContinuousWorker(context, "probe")
    {
        private int _runCount;
        private volatile bool _faultNext;
        private readonly TaskCompletionSource _resumed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool PausedHookCalled { get; private set; }
        public bool ResumedHookCalled { get; private set; }

        public void TriggerPermanentFault() => _faultNext = true;

        public async Task WaitForRunCountAsync(int expected)
        {
            var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(5);
            while (Volatile.Read(ref _runCount) < expected && DateTimeOffset.UtcNow < deadline)
            {
                await Task.Delay(15);
            }

            Assert.True(Volatile.Read(ref _runCount) >= expected);
        }

        public async Task WaitForStateAsync(WorkerState expected)
        {
            var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(5);
            while (State != expected && DateTimeOffset.UtcNow < deadline)
            {
                await Task.Delay(15);
            }

            Assert.Equal(expected, State);
        }

        public Task WaitForResumedAsync() => _resumed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        protected override ValueTask OnPausedAsync(CancellationToken cancellationToken)
        {
            PausedHookCalled = true;
            return ValueTask.CompletedTask;
        }

        protected override ValueTask OnResumedAsync(CancellationToken cancellationToken)
        {
            ResumedHookCalled = true;
            _resumed.TrySetResult();
            return ValueTask.CompletedTask;
        }

        protected override async Task RunAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _runCount);
            ReportActivity();
            while (!cancellationToken.IsCancellationRequested)
            {
                await WaitIfPausedAsync(cancellationToken);
                if (_faultNext)
                {
                    _faultNext = false;
                    throw new PermanentWorkerException("Simulated permanent failure");
                }

                await Task.Delay(15, cancellationToken);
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
        public void EnsureDirectories()
        {
            Directory.CreateDirectory(InstanceDirectory);
            Directory.CreateDirectory(DataDirectory);
            Directory.CreateDirectory(LogDirectory);
            Directory.CreateDirectory(TempDirectory);
        }
    }

    private sealed class NullCommandOutput : ICommandOutput
    {
        public bool IsJson => false;
        public void WriteLine(string? value) { }
        public void WriteError(string? value) { }
        public void WriteResult<T>(T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo, Func<T, string>? text = null) { }
    }
}
