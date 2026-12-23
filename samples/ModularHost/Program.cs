using WorkerKit.Hosting;

namespace WorkerKit.Samples.ModularHost;

/// <summary>
/// Reference modular host combining <see cref="WorkerAppBuilder.UseHostBuilder{TBuilder}(Func{string[], TBuilder}, Func{TBuilder, IHost})"/>,
/// self-contained modules, and an end-to-end MCP server.
/// </summary>
public sealed class Program
{
    public static async Task<int> Main(string[] args)
    {
        var app = WorkerApp.CreateBuilder<Program>(
            args,
            static options =>
            {
                options.Name = "ModularHost";
                options.ServiceName = "WorkerKitModularHost";
                options.EnvPrefix = "MODULARHOST";
            });

        app.UseHostBuilder(Host.CreateApplicationBuilder, static b => b.Build());
        app.AddModularHost();

        return await app.RunAsync();
    }
}
