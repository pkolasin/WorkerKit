using WorkerKit.Hosting;
using WorkerKit.Mcp;
using WorkerKit.Samples.ModularHost.Modules.Audit;
using WorkerKit.Samples.ModularHost.Modules.Ingest;

namespace WorkerKit.Samples.ModularHost;

/// <summary>Registers the sample modules and MCP server on a <see cref="WorkerAppBuilder"/>.</summary>
public static class ModularHostComposition
{
    /// <summary>
    /// Registers <see cref="IngestModule"/>, <see cref="AuditModule"/>, and the MCP server
    /// with health, configuration, command-catalog, and log-tail resources.
    /// </summary>
    /// <param name="app">The application builder.</param>
    /// <returns><paramref name="app"/>.</returns>
    public static WorkerAppBuilder AddModularHost(this WorkerAppBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        IHostModule[] modules =
        [
            new IngestModule(),
            new AuditModule(),
        ];

        foreach (var module in modules)
        {
            module.Register(app);
        }

        app.Commands.AddMcp(static mcp =>
            mcp.Resources
                .AddHealth()
                .AddConfig()
                .AddCommandCatalog()
                .AddLogTail());

        return app;
    }
}
