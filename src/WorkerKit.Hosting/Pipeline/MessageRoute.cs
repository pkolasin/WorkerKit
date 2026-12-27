using WorkerKit.Abstractions.Pipeline;
using WorkerKit.Abstractions.Queues;

namespace WorkerKit.Hosting.Pipeline;

/// <summary>
/// Describes a single destination route for <see cref="MessageRouter{T}"/>.
/// Works uniformly with <see cref="BoundedMemoryQueue{T}"/>, in-memory <see cref="IWorkQueueWriter{T}"/>,
/// and durable SQL queues (<c>SqlWorkQueue&lt;T&gt;</c>).
/// </summary>
/// <typeparam name="T">Payload type.</typeparam>
public sealed class MessageRoute<T>
{
    /// <summary>Creates a new message route.</summary>
    /// <param name="name">Logical route name.</param>
    /// <param name="target">Destination queue writer.</param>
    /// <param name="predicate">Optional filter predicate; when null, all messages match.</param>
    /// <param name="deliveryMode">Required (backpressure) or BestEffort (non-blocking). Default is Required.</param>
    /// <param name="clone">Optional payload cloner invoked before enqueuing to isolate mutable payloads across routes.</param>
    public MessageRoute(
        string name,
        IWorkQueueWriter<T> target,
        Func<T, bool>? predicate = null,
        MessageDeliveryMode deliveryMode = MessageDeliveryMode.Required,
        Func<T, T>? clone = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(target);
        Name = name.Trim();
        Target = target;
        Predicate = predicate;
        DeliveryMode = deliveryMode;
        Clone = clone;
    }

    /// <summary>Logical route name.</summary>
    public string Name { get; }

    /// <summary>Destination queue writer.</summary>
    public IWorkQueueWriter<T> Target { get; }

    /// <summary>Optional filter predicate.</summary>
    public Func<T, bool>? Predicate { get; }

    /// <summary>Delivery semantics for this route.</summary>
    public MessageDeliveryMode DeliveryMode { get; }

    /// <summary>Optional payload cloner invoked before enqueuing.</summary>
    public Func<T, T>? Clone { get; }
}
