using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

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
    public static async Task<int> RunWorkerKitAsync(
        this WebApplication app,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        var state = app.Services.GetService<WorkerWebHostState>()
            ?? throw new InvalidOperationException(
                "WorkerKit web host services are not registered. Call builder.AddWorkerKitWebHost(args) before building the WebApplication.");
        var commands = app.Services.GetRequiredService<WorkerCommands>();

        await using (app.ConfigureAwait(false))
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
    }
}
