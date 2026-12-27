using WorkerKit.Abstractions.Pipeline;

namespace WorkerKit.Hosting.Pipeline;

/// <summary>
/// Per-route outcome returned by <see cref="IMessageRouter{T}.RouteAsync"/>.
/// </summary>
/// <param name="Route">Matched route name.</param>
/// <param name="Result">Enqueue outcome reported by the route target.</param>
/// <param name="Delivered"><see langword="true"/> when the message was accepted into the target queue.</param>
public sealed record MessageRouteResult(
    string Route,
    MessageEnqueueResult Result,
    bool Delivered);
