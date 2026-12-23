using WorkerKit.Hosting;

namespace WorkerKit.Samples.SpectreDashboard;

/// <summary>Standalone reference host for the Spectre.Console CLI dashboard sample.</summary>
public sealed class Program
{
    public static async Task<int> Main(string[] args)
    {
        var app = WorkerApp.CreateBuilder<Program>(
            args,
            static options =>
            {
                options.Name = "SpectreDashboard";
                options.ServiceName = "WorkerKitSpectreDashboard";
                options.EnvPrefix = "SPECTREDASHBOARD";
            });

        app.AddSpectreDashboardSample();

        return await app.RunAsync();
    }
}
