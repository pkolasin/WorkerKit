using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WorkerKit.Abstractions.Instances;
using WorkerKit.Abstractions.Workers;
using WorkerKit.Hosting.DependencyInjection;
using WorkerKit.Hosting.Workers;

namespace WorkerKit.Hosting.Tests;

/// <summary>
/// Holds the worker loop inside the permanent-fault log message, after the worker has published
/// <see cref="WorkerState.Faulted"/> and before its controlled loop has exited.
/// </summary>
public sealed class FaultWindowLogGate : ILoggerProvider
{
    private readonly ManualResetEventSlim _entered = new(false);
    private readonly ManualResetEventSlim _release = new(false);

    public bool WaitUntilBlocked(TimeSpan timeout) => _entered.Wait(timeout);

    public void Release() => _release.Set();

    public ILogger CreateLogger(string categoryName) => new GateLogger(this);

    public void Dispose() => _release.Set();

    private sealed class GateLogger(FaultWindowLogGate gate) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (formatter(state, exception).Contains("stopped permanently", StringComparison.Ordinal))
            {
                gate._entered.Set();
                gate._release.Wait(TimeSpan.FromSeconds(30));
            }
        }
    }
}

public sealed class FaultWindowProbeWorker(WorkerContext context) : ContinuousWorker(context, "fault-window-probe")
{
    private int _runCount;
    private volatile bool _faultNext;

    public int RunCount => Volatile.Read(ref _runCount);

    public void FaultNextRun() => _faultNext = true;

    public async Task WaitForRunCountAsync(int expected)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(10);
        while (Volatile.Read(ref _runCount) < expected && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.True(Volatile.Read(ref _runCount) >= expected, $"Run count {Volatile.Read(ref _runCount)} did not reach {expected}.");
    }

    public async Task WaitForStateAsync(WorkerState expected)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(10);
        while (State != expected && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.Equal(expected, State);
    }

    protected override async Task RunAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _runCount);
        while (!cancellationToken.IsCancellationRequested)
        {
            if (_faultNext)
            {
                _faultNext = false;
                throw new PermanentWorkerException("Simulated permanent failure");
            }

            await Task.Delay(10, cancellationToken);
        }
    }
}

public sealed class FaultedWorkerControlRaceTests
{
    [Theory]
    [InlineData("restart")]
    [InlineData("stop")]
    [InlineData("start")]
    public async Task Control_request_while_permanently_faulted_loop_is_exiting_is_honored(string action)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "wk-fault-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        using var gate = new FaultWindowLogGate();
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.AddProvider(gate);
        builder.Services.AddSingleton<IInstanceContext>(new TempInstanceContext(tempDir));
        builder.Services.AddSingleton(WorkerKit.Abstractions.Identity.WorkerAppIdentity.FromAssembly(typeof(FaultedWorkerControlRaceTests).Assembly));
        builder.Services.AddWorkerKitInfrastructure(builder.Configuration, httpHealthListener: false);
        builder.Services.AddSingleton<FaultWindowProbeWorker>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<FaultWindowProbeWorker>());

        using var host = builder.Build();
        var controller = host.Services.GetRequiredService<IWorkerController>();
        var probe = host.Services.GetRequiredService<FaultWindowProbeWorker>();
        try
        {
            await host.StartAsync();
            await probe.WaitForRunCountAsync(1);

            probe.FaultNextRun();
            Assert.True(gate.WaitUntilBlocked(TimeSpan.FromSeconds(10)), "Worker did not reach the permanent-fault log.");
            Assert.Equal(WorkerState.Faulted, probe.State);

            var control = Task.Run(() => action switch
            {
                "restart" => controller.RestartAsync("fault-window-probe"),
                "stop" => controller.StopAsync("fault-window-probe"),
                _ => controller.StartAsync("fault-window-probe"),
            });

            // Give the control call time to observe the still-running loop before it exits.
            await Task.Delay(200);
            gate.Release();
            var result = await control.WaitAsync(TimeSpan.FromSeconds(20));

            if (action == "stop")
            {
                Assert.Equal(WorkerControlOutcome.Applied, result.Outcome);
                await probe.WaitForStateAsync(WorkerState.Stopped);
            }
            else
            {
                Assert.Equal(WorkerControlOutcome.Applied, result.Outcome);
                await probe.WaitForRunCountAsync(2);
            }
        }
        finally
        {
            gate.Release();
            await host.StopAsync();
            try { Directory.Delete(tempDir, recursive: true); } catch { }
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
}
