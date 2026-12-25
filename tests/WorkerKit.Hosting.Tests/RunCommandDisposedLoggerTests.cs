using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WorkerKit.Hosting.Cli;
using WorkerKit.Hosting.Cli.Commands;

namespace WorkerKit.Hosting.Tests;

/// <summary>
/// When host startup fails on Windows, the EventLog logger provider can throw
/// <see cref="ObjectDisposedException"/> ("Cannot access a disposed object. Object name: 'EventLogInternal'.")
/// from a later write, which <see cref="ILogger"/> reports as an <see cref="AggregateException"/>.
/// These tests simulate that provider on every platform.
/// </summary>
public sealed class RunCommandDisposedLoggerTests
{
    private const string StartupMessage = "Run command startup failed on purpose.";

    [Fact]
    public async Task Startup_failure_is_reported_when_the_critical_log_hits_a_disposed_provider()
    {
        using var directory = new TempDirectory();
        var provider = new ThrowingCriticalLoggerProvider(() => new ObjectDisposedException("EventLogInternal"));
        var plan = CreatePlan(directory.Path, provider);
        var previousError = Console.Error;
        var stderr = new StringWriter();
        Console.SetError(stderr);
        int exitCode;
        try
        {
            exitCode = await RunCommand.ExecuteAsync(plan, CancellationToken.None);
        }
        finally
        {
            Console.SetError(previousError);
        }

        Assert.True(provider.CriticalWrites > 0, "RunCommand should attempt to log the failure at critical level.");
        Assert.Equal(ExitCodes.Error, exitCode);
        Assert.Contains(StartupMessage, stderr.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("EventLogInternal", stderr.ToString(), StringComparison.Ordinal);
    }

    private static WorkerHostPlan CreatePlan(string instanceDirectory, ILoggerProvider provider)
    {
        var plan = new WorkerHostPlan(["run", "--instance-dir", instanceDirectory], identity: null)
        {
            OperatingSystemIntegration = false,
        };
        plan.Add(builder =>
        {
            builder.Logging.AddProvider(provider);
            builder.Services.AddHostedService<FailingStartupService>();
        });
        return plan;
    }

    private sealed class FailingStartupService : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => throw new InvalidOperationException(StartupMessage);

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>Throws the supplied exception from every critical write.</summary>
    private sealed class ThrowingCriticalLoggerProvider(Func<Exception> failure) : ILoggerProvider
    {
        private int _criticalWrites;

        public int CriticalWrites => Volatile.Read(ref _criticalWrites);

        public ILogger CreateLogger(string categoryName) => new ProviderLogger(this, failure);

        public void Dispose()
        {
        }

        private sealed class ProviderLogger(ThrowingCriticalLoggerProvider owner, Func<Exception> failure) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (logLevel == LogLevel.Critical)
                {
                    Interlocked.Increment(ref owner._criticalWrites);
                    throw failure();
                }
            }
        }
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Root = Directory.CreateTempSubdirectory("wk-runcommand-").FullName;
            // The instance name defaults to the directory name, which must be lowercase.
            Path = System.IO.Path.Combine(Root, "probe");
            Directory.CreateDirectory(Path);
        }

        public string Root { get; }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
