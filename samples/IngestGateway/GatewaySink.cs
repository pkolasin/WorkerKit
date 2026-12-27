using System.Collections.Concurrent;
using WorkerKit.Abstractions.Workers;

namespace WorkerKit.Samples.IngestGateway;

/// <summary>In-memory sink capturing processed messages, bound listener ports, and state transitions for inspection.</summary>
public sealed class GatewaySink
{
    public ConcurrentQueue<GatewayMessage> PrimaryProcessed { get; } = new();

    public ConcurrentQueue<GatewayMessage> SecondaryProcessed { get; } = new();

    public ConcurrentQueue<WorkerStateChangedEvent> StateEvents { get; } = new();

    public ConcurrentDictionary<string, int> BoundPorts { get; } = new(StringComparer.OrdinalIgnoreCase);
}
