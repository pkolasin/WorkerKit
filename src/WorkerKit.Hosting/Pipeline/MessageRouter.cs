using WorkerKit.Abstractions.Pipeline;
using WorkerKit.Abstractions.Queues;

namespace WorkerKit.Hosting.Pipeline;

/// <summary>
/// Default 1-to-N fan-out router over any combination of <see cref="BoundedMemoryQueue{T}"/> and <see cref="IWorkQueueWriter{T}"/> targets.
/// </summary>
/// <typeparam name="T">Payload type.</typeparam>
public sealed class MessageRouter<T> : IMessageRouter<T>
{
    private readonly MessageRoute<T>[] _routes;

    /// <summary>Creates a message router with the supplied routes.</summary>
    /// <param name="routes">Routes evaluated in order for each message.</param>
    public MessageRouter(IEnumerable<MessageRoute<T>> routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        _routes = routes.ToArray();
        for (var i = 0; i < _routes.Length; i++)
        {
            if (_routes[i] is null)
            {
                throw new ArgumentException("Routes collection must not contain null entries.", nameof(routes));
            }
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<MessageRoute<T>> Routes => _routes;

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<MessageRouteResult>> RouteAsync(T message, CancellationToken cancellationToken = default)
    {
        if (_routes.Length == 0)
        {
            return [];
        }

        var results = new List<MessageRouteResult>(_routes.Length);
        for (var i = 0; i < _routes.Length; i++)
        {
            var route = _routes[i];
            if (route.Predicate is not null && !route.Predicate(message))
            {
                continue;
            }

            var payload = route.Clone is not null ? route.Clone(message) : message;
            MessageEnqueueResult outcome;

            if (route.Target is IBoundedMessageQueue<T> bounded)
            {
                outcome = route.DeliveryMode == MessageDeliveryMode.BestEffort
                    ? bounded.TryEnqueue(payload)
                    : await bounded.EnqueueAsync(payload, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                try
                {
                    await route.Target.EnqueueAsync(payload, options: null, cancellationToken).ConfigureAwait(false);
                    outcome = MessageEnqueueResult.Enqueued;
                }
                catch (WorkQueueFullException)
                {
                    outcome = MessageEnqueueResult.DroppedWrite;
                }
            }

            var delivered = outcome is MessageEnqueueResult.Enqueued or MessageEnqueueResult.DroppedOldest;
            results.Add(new MessageRouteResult(route.Name, outcome, delivered));
        }

        return results;
    }
}
