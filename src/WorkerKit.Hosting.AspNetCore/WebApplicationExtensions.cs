using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace WorkerKit.Hosting.AspNetCore;

/// <summary>
/// Execution extensions for an ASP.NET Core <see cref="WebApplication"/> configured with WorkerKit.
/// </summary>
public static class WebApplicationExtensions
{
    /// <summary>
    /// Dispatches WorkerKit CLI arguments against <paramref name="app"/>.
    /// Diagnostic and application CLI commands execute in a DI scope without starting Kestrel or acquiring
    /// <see cref="InstanceLock"/>; <c>run</c> (or no command) validates startup options, acquires
    /// <see cref="InstanceLock"/> when enabled, starts Kestrel, and releases the lock after shutdown.
    /// </summary>
    /// <param name="app">The built <see cref="WebApplication"/>.</param>
    /// <param name="cancellationToken">Token used to stop the command or web host.</param>
    /// <returns>The process exit code.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="app"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// <see cref="WorkerWebHostBuilderExtensions.AddWorkerKitWebHost"/> was not called before building <paramref name="app"/>.
    /// </exception>
    /// <remarks>
    /// <para>
    /// <paramref name="app"/> is disposed before this method returns, except when <see cref="HostAbortedException"/> is thrown.
    /// <c>WebApplicationFactory&lt;TEntryPoint&gt;</c> throws that exception from the entry point after it captures the started host,
    /// and the captured host still needs the application's services. The exception propagates to the factory.
    /// </para>
    /// <para>
    /// When <c>run</c> executes on <c>Microsoft.AspNetCore.TestHost.TestServer</c>, the instance lock is not acquired,
    /// so parallel test factories in one process do not fail on the lock. Kestrel hosts still acquire it unless
    /// <c>Instance:RequireLock</c> is <see langword="false"/>.
    /// </para>
    /// </remarks>
    public static async Task<int> RunWorkerKitAsync(
        this WebApplication app,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        var state = app.Services.GetService<WorkerWebHostState>()
            ?? throw new InvalidOperationException(
                "WorkerKit web host services are not registered. Call builder.AddWorkerKitWebHost(args) before building the WebApplication.");
        var commands = app.Services.GetRequiredService<WorkerCommands>();

        // WebApplicationFactory<TEntryPoint> lets the entry point build and start the host, captures it, and then
        // aborts the entry point with HostAbortedException. The captured host keeps using the service provider,
        // so the application must not be disposed when that exception propagates.
        var aborted = false;
        var testServerHost = IsTestServer(app.Services);
        var startupFailed = false;
        try
        {
            var root = commands.Build();
            var parse = commands.Parse(state.Args);
            var selected = parse.CommandResult.Command;
            if (parse.Errors.Count == 0
                && !ReferenceEquals(selected, root)
                && selected.Name is not ("run" or "version" or "help"))
            {
                // Attach WebApplication's mapped endpoint data sources to the DI CompositeEndpointDataSource
                // so CLI commands (such as OpenAPI export) can inspect EndpointDataSource without starting Kestrel.
                var appDataSources = ((IEndpointRouteBuilder)app).DataSources.ToArray();
                if (appDataSources.Length > 0)
                {
                    app.UseRouting();
                    app.UseEndpoints(endpoints =>
                    {
                        foreach (var dataSource in appDataSources)
                        {
                            if (!endpoints.DataSources.Contains(dataSource))
                            {
                                endpoints.DataSources.Add(dataSource);
                            }
                        }
                    });
                }
            }
            return await commands.RunAsync(app, state.Args, cancellationToken).ConfigureAwait(false);
        }
        catch (HostAbortedException)
        {
            aborted = true;
            throw;
        }
        catch
        {
            // RunCommand rethrows startup failures on TestServer so WebApplicationFactory<TEntryPoint> can
            // surface them. The captured host must stay undisposed until DeferredHost.StartAsync has read
            // its services and observed the failure; disposing here races with that call and replaces the
            // startup exception with ObjectDisposedException for IServiceProvider.
            startupFailed = true;
            throw;
        }
        finally
        {
            if (!aborted && !(testServerHost && startupFailed))
            {
                await app.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private const string TestServerTypeName = "Microsoft.AspNetCore.TestHost.TestServer";

    /// <summary>
    /// True when <paramref name="services"/> hosts ASP.NET Core on <c>Microsoft.AspNetCore.TestHost.TestServer</c>.
    /// </summary>
    private static bool IsTestServer(IServiceProvider services)
    {
        var server = services.GetService(typeof(Microsoft.AspNetCore.Hosting.Server.IServer));
        return server is not null
            && string.Equals(server.GetType().FullName, TestServerTypeName, StringComparison.Ordinal);
    }
}
