using System.Text.Json.Serialization;

namespace WorkerKit.Samples.Vies.Queue;

[JsonSerializable(typeof(ViesQueuePayload))]
[JsonSerializable(typeof(ViesEnqueueResult))]
[JsonSerializable(typeof(ViesEnqueueBatchResult))]
[JsonSerializable(typeof(IReadOnlyList<ViesEnqueueResult>))]
[JsonSerializable(typeof(ViesStatsResult))]
internal sealed partial class ViesJsonContext : JsonSerializerContext
{
}

internal sealed record ViesEnqueueResult(string Id, string CountryCode, string VatNumber);

internal sealed record ViesEnqueueBatchResult(IReadOnlyList<ViesEnqueueResult> Items);

internal sealed record ViesStatsResult(long Pending, long Delayed, long Processing, long DeadLettered, long Completed);
