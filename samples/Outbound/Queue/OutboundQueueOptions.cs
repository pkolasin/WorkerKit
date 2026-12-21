namespace WorkerKit.Samples.Outbound.Queue;

/// <summary>
/// Extra settings on <c>Queue:outbound-queue</c>. All three example fields must be set to enqueue one item at start.
/// <see cref="Storage"/> is <c>InMemory</c> by default. <c>Sqlite</c> writes a local edge buffer under the instance data directory.
/// SQLite is single-node local disk only.
/// </summary>
public sealed class OutboundQueueOptions
{
    public const string SectionName = "Queue:outbound-queue";

    public string ExampleKind { get; set; } = "";

    public string ExampleDestination { get; set; } = "";

    public string ExampleBody { get; set; } = "";

    /// <summary><c>InMemory</c> (default) or <c>Sqlite</c>.</summary>
    public string Storage { get; set; } = "InMemory";

    /// <summary>SQLite file name or path. Relative paths resolve under <c>{instance}/data</c>.</summary>
    public string SqliteDatabasePath { get; set; } = "outbound-queue.db";
}
