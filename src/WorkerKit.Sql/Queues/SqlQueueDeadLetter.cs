namespace WorkerKit.Sql.Queues;

/// <summary>One quarantined SQL queue item.</summary>
/// <typeparam name="T">Payload type.</typeparam>
/// <param name="Id">Item id.</param>
/// <param name="Payload">Deserialized payload.</param>
/// <param name="Attempt">Claim count at failure.</param>
/// <param name="PartitionKey">Partition key, or null.</param>
/// <param name="Reason">Failure reason stored by <c>FailAsync</c>.</param>
/// <param name="FailedAt">UTC time of the failure.</param>
/// <param name="Headers">Headers stored with the item, or null.</param>
public sealed record SqlQueueDeadLetter<T>(
    string Id,
    T Payload,
    int Attempt,
    string? PartitionKey,
    string Reason,
    DateTimeOffset FailedAt,
    IReadOnlyDictionary<string, string>? Headers);
