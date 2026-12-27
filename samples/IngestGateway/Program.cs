using WorkerKit.Hosting;

namespace WorkerKit.Samples.IngestGateway;

/// <summary>
/// End-to-end sample host combining Step 1 (configured continuous workers, status reporting, watchdog, observers)
/// and Step 2 (bounded fan-out pipeline with batch partial ack &amp; dead-lettering, two-phase shutdown drain,
/// runtime worker controller, and local IPC).
/// </summary>
public sealed class Program
{
    public static async Task<int> Main(string[] args)
    {
        var app = WorkerApp.CreateBuilder<Program>(
            args,
            static options =>
            {
                options.Name = "IngestGateway";
                options.ServiceName = "WorkerKitIngestGateway";
                options.EnvPrefix = "INGESTGATEWAY";
            });

        app.AddModule<GatewayModule>();

        return await app.RunAsync();
    }
}
