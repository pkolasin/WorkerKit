using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WorkerKit.Hosting;
using WorkerKit.Hosting.DependencyInjection;
using WorkerKit.Mcp;

namespace WorkerKit.Samples.IngestGateway;

/// <summary>
/// Self-contained module registering the <c>tcp-listener</c> worker type, bounded fan-out queues,
/// output workers, state observer, and two-phase ordered pipeline shutdown.
/// </summary>
public sealed class GatewayModule : IWorkerModule
{
    public string Name => "ingest-gateway";

    public string? Description => "Configured TCP listeners, bounded fan-out queues, batch output workers, and local IPC control.";

    public IReadOnlyList<string>? WorkerTypes => ["tcp-listener"];

    public void Configure(WorkerAppBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.Commands.AddMcp(static mcp =>
        {
            mcp.Resources.AddHealth().AddWorkers();
        });

        app.ConfigureHost(static builder =>
        {
            builder.Services.TryAddSingleton<GatewaySink>();
            builder.Services.TryAddSingleton<GatewayQueues>();

            builder.Services.AddWorkerPipelineShutdown(builder.Configuration);
            builder.Services.AddWorkerStateObserver<GatewayStateObserver>();

            builder.Services.AddConfiguredWorkers(builder.Configuration, static types =>
            {
                types.Add("tcp-listener", static ctx => new TcpListenerWorker(ctx), TcpListenerWorker.ValidateConfiguration);
            });

            builder.Services.AddContinuousWorker<PrimaryOutputWorker>(builder.Configuration, "primary-output");
            builder.Services.AddContinuousWorker<SecondaryOutputWorker>(builder.Configuration, "secondary-output");
        });
    }
}
