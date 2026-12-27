using Microsoft.Extensions.Logging;
using WorkerKit.Abstractions.Pipeline;
using WorkerKit.Hosting.Pipeline;
using WorkerKit.Hosting.Workers;

namespace WorkerKit.Samples.IngestGateway;

/// <summary>
/// Output-phase worker consuming the primary queue in pinned batches with partial acknowledgment and dead-lettering
/// for malformed payloads (lines starting with <c>BAD:</c>).
/// </summary>
public sealed class PrimaryOutputWorker : ContinuousWorker
{
    private readonly GatewayQueues _queues;
    private readonly GatewaySink _sink;

    public PrimaryOutputWorker(
        WorkerContext context,
        GatewayQueues queues,
        GatewaySink sink,
        IWorkerShutdownCoordinator shutdownCoordinator)
        : base(context, "primary-output")
    {
        _queues = queues;
        _sink = sink;
        shutdownCoordinator.RegisterQueue(queues.Primary);
    }

    protected override WorkerPipelinePhase ShutdownPhase => WorkerPipelinePhase.Output;

    protected override async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await WaitIfPausedAsync(cancellationToken).ConfigureAwait(false);
            var batch = await _queues.Primary.PeekBatchAsync(maxCount: 16, cancellationToken).ConfigureAwait(false);
            if (batch.Items.Count == 0 && batch.IsCompleted)
            {
                Logger.LogInformation("Primary output worker drained all items and is stopping");
                return;
            }

            var processedInBatch = 0;
            try
            {
                for (var i = 0; i < batch.Items.Count; i++)
                {
                    var item = batch.Items[i];
                    if (item.Payload.StartsWith("BAD:", StringComparison.OrdinalIgnoreCase))
                    {
                        if (processedInBatch > 0)
                        {
                            await _queues.Primary.AcknowledgeAsync(processedInBatch, cancellationToken).ConfigureAwait(false);
                            processedInBatch = 0;
                            // Re-peek so the poison item is at the head of the active batch.
                            break;
                        }

                        await _queues.Primary.DeadLetterAsync(1, "Malformed payload prefix 'BAD:'", cancellationToken)
                            .ConfigureAwait(false);
                        await _queues.Primary.ReleaseBatchAsync(cancellationToken).ConfigureAwait(false);
                        Logger.LogWarning("Dead-lettered malformed message from {Source}", item.Source);
                        ReportActivity();
                        break;
                    }

                    _sink.PrimaryProcessed.Enqueue(item);
                    processedInBatch++;
                    ReportSuccess();
                }

                if (processedInBatch > 0)
                {
                    await _queues.Primary.AcknowledgeAsync(processedInBatch, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                await _queues.Primary.ReleaseBatchAsync(CancellationToken.None).ConfigureAwait(false);
                throw;
            }
        }
    }
}
