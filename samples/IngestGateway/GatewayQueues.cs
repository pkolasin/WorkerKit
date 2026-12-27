using WorkerKit.Abstractions.Pipeline;
using WorkerKit.Hosting.Pipeline;

namespace WorkerKit.Samples.IngestGateway;

/// <summary>Holds the primary and secondary bounded queues plus the 1-to-2 fan-out router.</summary>
public sealed class GatewayQueues
{
    public GatewayQueues(int primaryCapacity = 256, int secondaryCapacity = 64)
    {
        Primary = new BoundedMemoryQueue<GatewayMessage>(
            "primary",
            new BoundedQueueOptions
            {
                Capacity = primaryCapacity,
                FullMode = BoundedQueueFullMode.Wait,
                DeadLetterCapacity = 100,
            });
        Secondary = new BoundedMemoryQueue<GatewayMessage>(
            "secondary",
            new BoundedQueueOptions
            {
                Capacity = secondaryCapacity,
                FullMode = BoundedQueueFullMode.DropOldest,
                DeadLetterCapacity = 32,
            });
        Router = new MessageRouter<GatewayMessage>(
        [
            new MessageRoute<GatewayMessage>("primary", Primary, deliveryMode: MessageDeliveryMode.Required),
            new MessageRoute<GatewayMessage>("secondary", Secondary, deliveryMode: MessageDeliveryMode.BestEffort),
        ]);
    }

    public BoundedMemoryQueue<GatewayMessage> Primary { get; }

    public BoundedMemoryQueue<GatewayMessage> Secondary { get; }

    public IMessageRouter<GatewayMessage> Router { get; }
}
