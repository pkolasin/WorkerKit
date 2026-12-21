namespace WorkerKit.Samples.Vies.Queue;

/// <summary>
/// Extra settings bound beside <c>QueueWorkerOptions</c> on <c>Queue:vies-queue</c>.
/// Both country code and VAT number must be set before the worker enqueues a sample item at start.
/// <see cref="Storage"/> is <c>InMemory</c> by default.
/// <c>Sqlite</c> writes a local queue under the instance data directory.
/// <c>PostgreSql</c> and <c>SqlServer</c> need a connection string.
/// SQLite is single-node local disk only.
/// </summary>
public sealed class ViesQueueOptions
{
    public const string SectionName = "Queue:vies-queue";

    public const string InMemory = "InMemory";

    public const string Sqlite = "Sqlite";

    public const string PostgreSql = "PostgreSql";

    public const string SqlServer = "SqlServer";

    public string CountryCode { get; set; } = "";

    public string VatNumber { get; set; } = "";

    /// <summary>VAT ids enqueued by the weekday <c>vies-refresh</c> worker, for example <c>DE123456789</c>.</summary>
    public string[] VatIds { get; set; } = [];

    /// <summary><c>InMemory</c> (default), <c>Sqlite</c>, <c>PostgreSql</c>, or <c>SqlServer</c>.</summary>
    public string Storage { get; set; } = InMemory;

    /// <summary>SQLite file name or path. Relative paths resolve under <c>{instance}/data</c>.</summary>
    public string SqliteDatabasePath { get; set; } = "vies-queue.db";

    /// <summary>
    /// Connection string for <c>PostgreSql</c> and <c>SqlServer</c>.
    /// When empty, <c>Data:ConnectionString</c> is used.
    /// </summary>
    public string ConnectionString { get; set; } = "";
}
