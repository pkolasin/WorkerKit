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
    /// <remarks>
    /// Modules use the class-based <see cref="IWorkerModule"/> style through <c>AddModule&lt;T&gt;()</c>.
    /// Each module is added to the shared <see cref="IWorkerModuleCatalog"/>, which the built-in
    /// <c>modules</c> command lists. <c>AddModule&lt;T&gt;()</c> is idempotent by module name
    /// (ignoring case): adding the same module again skips it, so its services, health checks,
    /// and commands are not registered twice.
    /// </remarks>
    public static WorkerAppBuilder AddModularHost(this WorkerAppBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.AddModule<IngestModule>();
        app.AddModule<AuditModule>();

        // Idempotent: a repeated registration of the same module (for example from shared composition
        // code) is ignored instead of duplicating the ingest health check or commands.
        app.AddModule<IngestModule>();

        app.Commands.AddMcp(static mcp =>
            mcp.Resources
                .AddHealth()
                .AddConfig()
                .AddCommandCatalog()
                .AddLogTail());

        return app;
    }
}
