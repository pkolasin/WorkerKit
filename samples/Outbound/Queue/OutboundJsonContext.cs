using System.Text.Json.Serialization;

namespace WorkerKit.Samples.Outbound.Queue;

[JsonSerializable(typeof(OutboundMessage))]
[JsonSerializable(typeof(OutboundEnqueueResult))]
[JsonSerializable(typeof(OutboundStatsResult))]
internal sealed partial class OutboundJsonContext : JsonSerializerContext
{
}

internal sealed record OutboundEnqueueResult(string Id, string Kind, string Destination);

internal sealed record OutboundStatsResult(long Pending, long Delayed, long Processing, long DeadLettered, long Completed);
