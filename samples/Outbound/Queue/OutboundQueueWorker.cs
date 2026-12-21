using WorkerKit.Abstractions.Options;
using WorkerKit.Abstractions.Queues;
using WorkerKit.Hosting.Workers;

namespace WorkerKit.Samples.Outbound.Queue;

/// <summary>
/// Outbound queue worker. <c>Queue:outbound-queue:Enabled</c> defaults to false.
/// </summary>
public sealed class OutboundQueueWorker : QueueWorker<OutboundMessage>
{
    public const string WorkerNameValue = "outbound-queue";

    private readonly IWorkQueueWriter<OutboundMessage> _writer;
    private readonly IOptionsMonitor<OutboundQueueOptions> _outbound;

    public OutboundQueueWorker(
        WorkerContext context,
        IWorkQueue<OutboundMessage> queue,
        IWorkQueueWriter<OutboundMessage> writer,
        IOptionsMonitor<QueueWorkerOptions> options,
        IOptionsMonitor<OutboundQueueOptions> outbound)
        : base(context, queue, options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(outbound);
        _writer = writer;
        _outbound = outbound;
    }

    protected override string WorkerName => WorkerNameValue;

    protected override void LogDisabled()
    {
        Logger.LogInformation("Outbound queue worker is disabled (Queue:outbound-queue:Enabled = false)");
    }

    protected override async Task OnStartingAsync(CancellationToken cancellationToken)
    {
        var options = _outbound.CurrentValue;
        if (string.IsNullOrWhiteSpace(options.ExampleKind)
            || string.IsNullOrWhiteSpace(options.ExampleDestination)
            || string.IsNullOrWhiteSpace(options.ExampleBody))
        {
            Logger.LogInformation(
                "Outbound queue worker started. Set Queue:outbound-queue:ExampleKind, ExampleDestination, and ExampleBody to enqueue one item");
            return;
        }

        var message = new OutboundMessage(options.ExampleKind.Trim(), options.ExampleDestination.Trim(), options.ExampleBody);
        await _writer.EnqueueAsync(
                message,
                new WorkItemEnqueueOptions(PartitionKey: message.Kind + ":" + message.Destination),
                cancellationToken)
            .ConfigureAwait(false);
        Logger.LogInformation("Enqueued outbound {Kind} to {Destination}", message.Kind, message.Destination);
    }
}
