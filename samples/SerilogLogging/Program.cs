using WorkerKit.Hosting;

namespace WorkerKit.Samples.SerilogLogging;

/// <summary>Standalone reference host for <c>WorkerKit.Logging.Serilog</c>.</summary>
public sealed class Program
{
    public static async Task<int> Main(string[] args)
    {
        var app = WorkerApp.CreateBuilder<Program>(args);
        app.AddSerilogSample();
        return await app.RunAsync();
    }
}
