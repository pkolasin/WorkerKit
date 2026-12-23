using WorkerKit.Hosting;
using WorkerKit.Mcp;
using WorkerKit.Samples.OpenMeteo;
using WorkerKit.Samples.Outbound;
using WorkerKit.Samples.Vies;

namespace ExampleHost.Composition;

/// <summary>
/// Sample composition root. A connector replaces this with its own extension:
/// <c>app.Commands.Add&lt;MyCommand&gt;()</c> and <c>app.ConfigureHost(builder =&gt; builder.AddMyConnector())</c>.
/// </summary>
public static class ExampleConnectorExtensions
{
    public static WorkerAppBuilder AddExampleConnector(this WorkerAppBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.AddVies();
        app.AddOpenMeteo();
        app.ConfigureHost(static builder => builder.AddExampleScheduledWorkers());
        app.AddViesQueue();
        app.AddOutbound();
        app.Commands.AddMcp(ConfigureMcp);
        return app;
    }

    /// <summary>Selects the MCP resources this host lists.</summary>
    /// <param name="mcp">Options for <c>mcp serve</c>.</param>
    public static void ConfigureMcp(McpCommandOptions mcp)
    {
        ArgumentNullException.ThrowIfNull(mcp);
        mcp.Resources.AddHealth().AddConfig().AddCommandCatalog().AddLogTail();
    }

    public static IHostApplicationBuilder AddExampleConnector(this IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddVies();
        builder.AddOpenMeteo();
        builder.AddExampleScheduledWorkers();
        builder.AddViesQueue();
        builder.AddOutbound();
        return builder;
    }
}
