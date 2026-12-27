using Microsoft.Extensions.Logging;
using WorkerKit.Abstractions.Workers;

namespace WorkerKit.Samples.IngestGateway;

/// <summary>Logs and records worker lifecycle state transitions.</summary>
public sealed class GatewayStateObserver(GatewaySink sink, ILogger<GatewayStateObserver> logger) : IWorkerStateObserver
{
    public ValueTask OnStateChangedAsync(WorkerStateChangedEvent @event, CancellationToken cancellationToken = default)
    {
        sink.StateEvents.Enqueue(@event);
        logger.LogInformation(
            "Worker {Worker} transitioned {Previous} -> {Current} ({Kind})",
            @event.WorkerName,
            @event.PreviousState,
            @event.CurrentState,
            @event.ChangeKind);
        return ValueTask.CompletedTask;
    }
}
