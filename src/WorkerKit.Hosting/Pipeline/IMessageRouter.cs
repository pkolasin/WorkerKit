namespace WorkerKit.Hosting.Pipeline;

/// <summary>
/// Fan-out 1-to-N message router dispatching payloads to matching <see cref="MessageRoute{T}"/> targets.
/// </summary>
/// <typeparam name="T">Payload type.</typeparam>
public interface IMessageRouter<T>
{
    /// <summary>Configured routes evaluated in order.</summary>
    IReadOnlyList<MessageRoute<T>> Routes { get; }

    /// <summary>Routes <paramref name="message"/> to every matching destination.</summary>
    /// <param name="message">Payload to dispatch.</param>
    /// <param name="cancellationToken">Token the caller can use to cancel delivery to required routes.</param>
    /// <returns>Per-route outcomes for every route whose predicate matched.</returns>
    ValueTask<IReadOnlyList<MessageRouteResult>> RouteAsync(T message, CancellationToken cancellationToken = default);
}
