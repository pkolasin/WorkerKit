namespace WorkerKit.Abstractions.Workers;

/// <summary>
/// Asynchronous observer notified when registered workers change state or undergo supervised restarts.
/// Observers are invoked asynchronously on a background channel so slow or failing observers do not block workers.
/// </summary>
public interface IWorkerStateObserver
{
    /// <summary>Handles a worker lifecycle event.</summary>
    /// <param name="change">Event describing the transition or supervision action.</param>
    /// <param name="cancellationToken">Token cancelled when the host stops dispatching events.</param>
    /// <returns>A value task that completes when the observer has processed the event.</returns>
    ValueTask OnStateChangedAsync(WorkerStateChangedEvent change, CancellationToken cancellationToken);
}
