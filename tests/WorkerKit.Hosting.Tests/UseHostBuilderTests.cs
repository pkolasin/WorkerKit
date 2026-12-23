using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using WorkerKit.Abstractions.Commands;
using WorkerKit.Abstractions.Instances;
using WorkerKit.Abstractions.Workers;
using WorkerKit.Hosting.Cli;
using WorkerKit.Hosting.Health;

namespace WorkerKit.Hosting.Tests;

public sealed class UseHostBuilderTests
{
    [Fact]
    public void UseHostBuilder_throws_ArgumentNullException_for_null_delegates()
    {
        var app = WorkerApp.CreateBuilder<UseHostBuilderTests>(["version"]);

        Assert.Throws<ArgumentNullException>(() =>
            app.UseHostBuilder<HostApplicationBuilder, IHost>(null!, static b => b.Build()));
        Assert.Throws<ArgumentNullException>(() =>
            app.UseHostBuilder<HostApplicationBuilder, IHost>(Host.CreateApplicationBuilder, null!));
        Assert.Throws<ArgumentNullException>(() =>
            app.UseHostBuilder<HostApplicationBuilder>(null!, static b => b.Build()));
        Assert.Throws<ArgumentNullException>(() =>
            app.UseHostBuilder<HostApplicationBuilder>(Host.CreateApplicationBuilder, null!));
    }

    [Fact]
    public void BuildHost_throws_InvalidOperationException_after_UseHostBuilder()
    {
        var app = WorkerApp.CreateBuilder<UseHostBuilderTests>(["version"]);
        app.UseHostBuilder(Host.CreateApplicationBuilder, static b => b.Build());

        var exception = Assert.Throws<InvalidOperationException>(() => app.BuildHost(operatingSystemIntegration: false));
        Assert.Contains("UseHostBuilder", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UseHostBuilder_throws_InvalidOperationException_after_RunAsync()
    {
        var app = WorkerApp.CreateBuilder<UseHostBuilderTests>(["version"]);
        Assert.Equal(ExitCodes.Success, await app.RunAsync());

        Assert.Throws<InvalidOperationException>(() =>
            app.UseHostBuilder(Host.CreateApplicationBuilder, static b => b.Build()));
    }

    [Fact]
    public async Task Version_and_help_do_not_call_createBuilder()
    {
        var directory = Path.Combine(Path.GetTempPath(), "wk-uhb-nohost-" + Guid.NewGuid().ToString("N"));
        var createCalls = 0;

        foreach (var command in new[] { "version", "help" })
        {
            var app = WorkerApp.CreateBuilder<UseHostBuilderTests>([command, "--instance-dir", directory]);
            app.UseHostBuilder(
                args =>
                {
                    createCalls++;
                    return Host.CreateApplicationBuilder(args);
                },
                static b => b.Build());

            var code = await app.RunAsync();
            Assert.Equal(ExitCodes.Success, code);
        }

        Assert.Equal(0, createCalls);
        Assert.False(Directory.Exists(directory));
    }

    [Fact]
    public async Task Run_invokes_configureRunHost_and_starts_the_custom_host()
    {
        var directory = CreateTempInstanceDir("run");
        var events = new List<string>();
        using var cts = new CancellationTokenSource();
        TrackingHost? builtHost = null;

        var app = WorkerApp.CreateBuilder<UseHostBuilderTests>(["run", "--instance-dir", directory]);
        app.UseOperatingSystemIntegration(false);
        app.ConfigureHost(builder =>
        {
            Assert.Contains(builder.Services, d => d.ServiceType == typeof(IWorkerHeartbeat));
            events.Add("configureHost:" + builder.GetInstance().InstanceName);
        });
        app.UseHostBuilder(
            args =>
            {
                events.Add("createBuilder");
                return Host.CreateApplicationBuilder(args);
            },
            builder =>
            {
                events.Add("buildHost");
                builtHost = new TrackingHost(builder.Build(), () =>
                {
                    events.Add("startAsync");
                    cts.Cancel();
                });
                return builtHost;
            },
            configureOptions: options =>
            {
                options.HttpHealthListener = false;
                options.EnableTelemetry = false;
            },
            configureRunHost: host =>
            {
                Assert.Same(builtHost, host);
                events.Add("configureRunHost");
            });

        var code = await app.RunAsync(cts.Token);

        Assert.Equal(ExitCodes.Success, code);
        Assert.NotNull(builtHost);
        Assert.True(builtHost.Started);
        Assert.Equal(
            ["createBuilder", "configureHost:" + Path.GetFileName(directory), "buildHost", "configureRunHost", "startAsync"],
            events);
    }

    [Theory]
    [InlineData("check-config", ExitCodes.Success)]
    [InlineData("health", 2)]
    [InlineData("probe", ExitCodes.Success)]
    public async Task Non_run_commands_build_host_without_calling_configureRunHost_or_StartAsync(
        string command,
        int expectedExitCode)
    {
        var directory = CreateTempInstanceDir("cmd");
        var createCalled = false;
        var configureRunHostCalled = false;
        TrackingHost? builtHost = null;
        ProbeCommand.Reset();

        var app = WorkerApp.CreateBuilder<UseHostBuilderTests>([command, "--instance-dir", directory]);
        app.UseOperatingSystemIntegration(false);
        app.Commands.Add<ProbeCommand>();
        app.ConfigureHost(builder => builder.Services.AddSingleton(new ProbeMarker("from-configure-host")));
        app.UseHostBuilder(
            args =>
            {
                createCalled = true;
                return Host.CreateApplicationBuilder(args);
            },
            builder =>
            {
                builtHost = new TrackingHost(builder.Build());
                return builtHost;
            },
            configureOptions: options => options.HttpHealthListener = false,
            configureRunHost: _ => configureRunHostCalled = true);

        var code = await app.RunAsync();

        Assert.Equal(expectedExitCode, code);
        Assert.True(createCalled);
        Assert.False(configureRunHostCalled);
        Assert.NotNull(builtHost);
        Assert.False(builtHost.Started);

        if (command == "probe")
        {
            Assert.Equal("from-configure-host", ProbeCommand.SeenMarker);
            Assert.Equal(Path.GetFileName(directory), ProbeCommand.SeenInstanceName);
            Assert.False(ProbeCommand.HadHttpHealthListener);
        }
    }

    [Fact]
    public async Task Single_type_parameter_overload_runs_custom_command_with_WorkerKit_services()
    {
        var directory = CreateTempInstanceDir("single");
        ProbeCommand.Reset();

        var app = WorkerApp.CreateBuilder<UseHostBuilderTests>(["probe", "--instance-dir", directory]);
        app.UseOperatingSystemIntegration(false);
        app.Commands.Add<ProbeCommand>();
        app.ConfigureHost(builder => builder.Services.AddSingleton(new ProbeMarker("single-overload")));
        app.UseHostBuilder(
            Host.CreateApplicationBuilder,
            static builder => builder.Build(),
            options => options.HttpHealthListener = false);

        var code = await app.RunAsync();

        Assert.Equal(ExitCodes.Success, code);
        Assert.Equal("single-overload", ProbeCommand.SeenMarker);
        Assert.Equal(Path.GetFileName(directory), ProbeCommand.SeenInstanceName);
        Assert.False(ProbeCommand.HadHttpHealthListener);
    }

    private static string CreateTempInstanceDir(string tag)
    {
        var path = Path.Combine(Path.GetTempPath(), $"wk-uhb-{tag}-{Guid.NewGuid():N}"[..24]);
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed record ProbeMarker(string Value);

    private sealed class ProbeCommand : IWorkerCommand
    {
        public static string? SeenMarker { get; private set; }
        public static string? SeenInstanceName { get; private set; }
        public static bool HadHttpHealthListener { get; private set; }

        public static void Reset()
        {
            SeenMarker = null;
            SeenInstanceName = null;
            HadHttpHealthListener = false;
        }

        public static CommandSpec Spec { get; } = new("probe", "Inspect the custom host.");

        private readonly ProbeMarker _marker;
        private readonly IInstanceContext _instance;
        private readonly IEnumerable<IHostedService> _hostedServices;

        public ProbeCommand(
            ProbeMarker marker,
            IInstanceContext instance,
            IEnumerable<IHostedService> hostedServices)
        {
            _marker = marker;
            _instance = instance;
            _hostedServices = hostedServices;
        }

        public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
        {
            SeenMarker = _marker.Value;
            SeenInstanceName = _instance.InstanceName;
            HadHttpHealthListener = _hostedServices.Any(service => service is HealthEndpointWorker);
            return Task.FromResult(ExitCodes.Success);
        }
    }

    private sealed class TrackingHost : IHost
    {
        private readonly IHost _inner;
        private readonly Action? _onStart;

        public TrackingHost(IHost inner, Action? onStart = null)
        {
            _inner = inner;
            _onStart = onStart;
        }

        public bool Started { get; private set; }

        public IServiceProvider Services => _inner.Services;

        public Task StartAsync(CancellationToken cancellationToken = default)
        {
            Started = true;
            _onStart?.Invoke();
            return _inner.StartAsync(cancellationToken);
        }

        public Task StopAsync(CancellationToken cancellationToken = default)
            => _inner.StopAsync(cancellationToken);

        public void Dispose() => _inner.Dispose();
    }
}
