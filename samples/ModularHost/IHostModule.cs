using WorkerKit.Hosting;

namespace WorkerKit.Samples.ModularHost;

/// <summary>
/// Self-contained application module that registers its own options, workers, health checks,
/// and CLI/MCP commands on a <see cref="WorkerAppBuilder"/>.
/// </summary>
public interface IHostModule
{
    /// <summary>Registers the module's host services and commands.</summary>
    /// <param name="app">The application builder.</param>
    void Register(WorkerAppBuilder app);
}
