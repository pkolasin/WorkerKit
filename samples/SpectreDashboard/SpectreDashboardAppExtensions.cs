using Microsoft.Extensions.DependencyInjection.Extensions;
using Spectre.Console;
using WorkerKit.Abstractions.Queues;
using WorkerKit.Hosting;

namespace WorkerKit.Samples.SpectreDashboard;

/// <summary>Registers the Spectre.Console dashboard command and in-process demo workers.</summary>
public static class SpectreDashboardAppExtensions
{
    /// <summary>HTTP client name used by <c>dashboard --mode inspect --url</c>.</summary>
    public const string InspectHttpClientName = "dashboard-inspect";

    /// <summary>
    /// Adds the <c>dashboard</c> command and its supporting services to <paramref name="app"/>.
    /// </summary>
    /// <param name="app">WorkerKit application builder.</param>
    /// <param name="consoleFactory">Optional console factory override for deterministic testing.</param>
    /// <returns>The same <paramref name="app"/> instance.</returns>
    public static WorkerAppBuilder AddSpectreDashboardSample(
        this WorkerAppBuilder app,
        IDashboardConsoleFactory? consoleFactory = null)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.ConfigureHost(builder =>
        {
            builder.Services.AddSingleton<DemoQueueState>();
            builder.Services.AddSingleton<IQueuePendingSource>(sp => sp.GetRequiredService<DemoQueueState>());
            builder.Services.AddSingleton<IngestDemoWorker>();
            builder.Services.AddSingleton<SyncDemoWorker>();

            if (consoleFactory is not null)
            {
                builder.Services.Replace(ServiceDescriptor.Singleton(consoleFactory));
            }
            else
            {
                builder.Services.TryAddSingleton<IDashboardConsoleFactory, DefaultDashboardConsoleFactory>();
            }

            builder.Services.AddHttpClient(InspectHttpClientName, client =>
            {
                client.Timeout = TimeSpan.FromSeconds(5);
            });
        });

        app.Commands.Add<DashboardCommand>();
        return app;
    }

    /// <summary>
    /// Overload accepting a delegate factory for <see cref="IAnsiConsole"/> in tests.
    /// </summary>
    public static WorkerAppBuilder AddSpectreDashboardSample(
        this WorkerAppBuilder app,
        Func<IAnsiConsole> consoleFactory,
        bool isOutputRedirected = false,
        bool isNoColor = false,
        bool isDumbTerminal = false)
    {
        ArgumentNullException.ThrowIfNull(consoleFactory);
        return app.AddSpectreDashboardSample(
            new DelegateDashboardConsoleFactory(consoleFactory, isOutputRedirected, isNoColor, isDumbTerminal));
    }
}
