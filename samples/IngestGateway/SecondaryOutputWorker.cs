using Microsoft.Extensions.Logging;
using WorkerKit.Abstractions.Pipeline;
using WorkerKit.Hosting.Pipeline;
using WorkerKit.Hosting.Workers;

namespace WorkerKit.Samples.IngestGateway;

/// <summary>Best-effort secondary output worker draining the secondary queue via <c>ReadAllAsync</c>.</summary>
public sealed class SecondaryOutputWorker : ContinuousWorker
{
    private readonly GatewayQueues _queues;
    private readonly GatewaySink _sink;

    public SecondaryOutputWorker(
        WorkerContext context,
        GatewayQueues queues,
        GatewaySink sink,
        IWorkerShutdownCoordinator shutdownCoordinator)
        : base(context, "secondary-output")
    {
        _queues = queues;
        _sink = sink;
        shutdownCoordinator.RegisterQueue(queues.Secondary);
    }

    protected override WorkerPipelinePhase ShutdownPhase => WorkerPipelinePhase.Output;

    protected override async Task RunAsync(CancellationToken cancellationToken)
    {
        await foreach (var item in _queues.Secondary.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            await WaitIfPausedAsync(cancellationToken).ConfigureAwait(false);
            _sink.SecondaryProcessed.Enqueue(item);
            ReportSuccess();
        }

        Logger.LogInformation("Secondary output worker drained all items and is stopping");
    }
}
