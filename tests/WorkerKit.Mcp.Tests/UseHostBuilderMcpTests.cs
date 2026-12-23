using Microsoft.Extensions.Hosting;
using WorkerKit.Hosting;
using WorkerKit.Hosting.Cli;

namespace WorkerKit.Mcp.Tests;

public sealed class UseHostBuilderMcpTests
{
    [Fact]
    public async Task Mcp_serve_builds_custom_host_without_calling_configureRunHost_or_StartAsync()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"wk-uhb-mcp-{Guid.NewGuid():N}"[..24]);
        Directory.CreateDirectory(directory);
        var createCalled = false;
        var configureRunHostCalled = false;
        TrackingHost? builtHost = null;

        var app = WorkerApp.CreateBuilder<UseHostBuilderMcpTests>(["mcp", "serve", "--instance-dir", directory]);
        app.UseOperatingSystemIntegration(false);
        app.Commands.Add<ProbeCommand>();
        app.Commands.AddMcp();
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
            configureOptions: static options => options.HttpHealthListener = false,
            configureRunHost: _ => configureRunHostCalled = true);

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var code = await app.RunAsync(cts.Token);

        Assert.Equal(ExitCodes.Success, code);
        Assert.True(createCalled);
        Assert.False(configureRunHostCalled);
        Assert.NotNull(builtHost);
        Assert.False(builtHost.Started);
    }

    private sealed class TrackingHost(IHost inner) : IHost
    {
        public bool Started { get; private set; }

        public IServiceProvider Services => inner.Services;

        public Task StartAsync(CancellationToken cancellationToken = default)
        {
            Started = true;
            return inner.StartAsync(cancellationToken);
        }

        public Task StopAsync(CancellationToken cancellationToken = default)
            => inner.StopAsync(cancellationToken);

        public void Dispose() => inner.Dispose();
    }
}
