namespace WorkerKit.Abstractions.Pipeline;

/// <summary>
/// Controls how a fan-out message router delivers messages to a route target.
/// </summary>
public enum MessageDeliveryMode
{
    /// <summary>Delivers asynchronously, applying target backpressure and surfacing delivery failures.</summary>
    Required = 0,

    /// <summary>Attempts non-blocking delivery and treats full or unavailable targets as dropped writes without blocking other routes.</summary>
    BestEffort = 1,
}
