using WorkerKit.Hosting;

namespace WorkerKit.Samples.Outbound;

/// <summary>Standalone outbound host. ExampleHost still composes the same <c>AddOutbound</c> registration.</summary>
public sealed class Program
{
    public static async Task<int> Main(string[] args)
    {
        var app = WorkerApp.CreateBuilder<Program>(args);
        app.AddOutbound();
        return await app.RunAsync();
    }
}
