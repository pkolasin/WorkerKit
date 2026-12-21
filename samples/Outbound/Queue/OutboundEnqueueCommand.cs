using WorkerKit.Abstractions.Commands;
using WorkerKit.Abstractions.Queues;
using WorkerKit.Hosting.Cli;

namespace WorkerKit.Samples.Outbound.Queue;

/// <summary>Enqueues one outbound MQTT or SMS item through <see cref="IWorkQueueWriter{T}"/>.</summary>
public sealed class OutboundEnqueueCommand(IWorkQueueWriter<OutboundMessage> writer, ICommandOutput output) : IWorkerCommand
{
    public static readonly CommandOption<string> Kind = new("--kind", "mqtt or sms.") { Required = true };

    public static readonly CommandOption<string> Destination = new("--destination", "MQTT topic or SMS recipient.") { Required = true };

    public static readonly CommandOption<string> Body = new("--body", "Payload body.") { Required = true };

    public static CommandSpec Spec { get; } = new("enqueue", "Enqueue one outbound MQTT or SMS item.")
    {
        Kind,
        Destination,
        Body,
    };

    public async Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
    {
        var message = new OutboundMessage(
            (args.Get(Kind) ?? "").Trim(),
            (args.Get(Destination) ?? "").Trim(),
            args.Get(Body) ?? "");
        var id = await writer.EnqueueAsync(
                message,
                new WorkItemEnqueueOptions(PartitionKey: message.Kind + ":" + message.Destination),
                cancellationToken)
            .ConfigureAwait(false);
        var result = new OutboundEnqueueResult(id, message.Kind, message.Destination);
        output.WriteResult(result, OutboundJsonContext.Default.OutboundEnqueueResult, value => value.Id);
        return ExitCodes.Success;
    }
}
