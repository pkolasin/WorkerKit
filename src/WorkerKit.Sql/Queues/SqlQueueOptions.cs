namespace WorkerKit.Sql.Queues;

/// <summary>
/// Settings for <see cref="SqlWorkQueue{T}"/>.
/// SQLite is a single-node local-disk store. Do not place the database file on shared network storage used by more than one replica.
/// </summary>
public sealed class SqlQueueOptions
{
    /// <summary>Default logical queue name. The value is <c>default</c>.</summary>
    public const string DefaultQueueName = "default";

    /// <summary>Default queue table. The value is <c>worker_kit_queue_item</c>.</summary>
    public const string DefaultTableName = "worker_kit_queue_item";

    /// <summary>Default migration history table. The value is <c>worker_kit_queue_schema_migration</c>.</summary>
    public const string DefaultMigrationHistoryTableName = "worker_kit_queue_schema_migration";

    /// <summary>Logical queue name stored in <c>queue_name</c>. Several queues can share one table.</summary>
    /// <remarks>The initializer is <see cref="DefaultQueueName"/>.</remarks>
    public string QueueName { get; set; } = DefaultQueueName;

    /// <summary>Physical table that stores queue rows.</summary>
    /// <remarks>The initializer is <see cref="DefaultTableName"/>.</remarks>
    public string TableName { get; set; } = DefaultTableName;

    /// <summary>
    /// Optional schema for PostgreSQL and SQL Server.
    /// SQLite rejects a non-empty value.
    /// </summary>
    public string? SchemaName { get; set; }

    /// <summary>History table used by queue migrations. It is separate from application migrations.</summary>
    /// <remarks>The initializer is <see cref="DefaultMigrationHistoryTableName"/>.</remarks>
    public string MigrationHistoryTableName { get; set; } = DefaultMigrationHistoryTableName;

    /// <summary>When true, the first queue operation applies pending queue migrations.</summary>
    /// <remarks>The initializer is <c>true</c>.</remarks>
    public bool AutoMigrate { get; set; } = true;

    /// <summary>When true, claim never leases two live items with the same partition key and keeps FIFO order for that key.</summary>
    /// <remarks>The initializer is <c>true</c>.</remarks>
    public bool EnforcePartitionKeyOrdering { get; set; } = true;

    /// <summary>When true, <c>CompleteAsync</c> deletes the row. When false, the row stays with status <c>completed</c>.</summary>
    /// <remarks>The initializer is <c>true</c>.</remarks>
    public bool DeleteOnComplete { get; set; } = true;

    /// <summary>Default age used by <see cref="SqlWorkQueue{T}.PruneAsync"/> for completed rows.</summary>
    /// <remarks>The initializer is 7 days.</remarks>
    public TimeSpan CompletedRetention { get; set; } = TimeSpan.FromDays(7);

    /// <summary>Default age used by <see cref="SqlWorkQueue{T}.PruneAsync"/> for dead-letter rows.</summary>
    /// <remarks>The initializer is 30 days.</remarks>
    public TimeSpan DeadLetterRetention { get; set; } = TimeSpan.FromDays(30);

    /// <summary>How long <see cref="SqlWorkQueue{T}.PendingCount"/> may reuse the last database count.</summary>
    /// <remarks>The initializer is 5 seconds.</remarks>
    public TimeSpan PendingCountCacheDuration { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Worker id written to <c>leased_by</c> as the prefix of each lease id, <c>{workerId}#{guid}</c>.
    /// Null builds <c>{InstanceName}:{MachineName}:{PID}:{Guid8}</c> when the queue is constructed.
    /// At most 367 characters, so the lease id fits <c>leased_by</c> (<c>NVARCHAR(400)</c> on SQL Server).
    /// </summary>
    public string? WorkerId { get; set; }

    /// <summary>
    /// Optional provider override for a hybrid host whose <c>Data:Provider</c> is PostgreSQL or SQL Server while this queue uses local SQLite.
    /// </summary>
    public WorkerKitSqlProvider? Provider { get; set; }

    /// <summary>Optional connection string override. When set, the queue opens connections itself and does not register a second <c>IDbConnectionFactory</c>.</summary>
    public string? ConnectionString { get; set; }

    /// <summary>
    /// SQLite edge shortcut, for example <c>queue.db</c>.
    /// A relative path is resolved against <c>IInstanceContext.DataDirectory</c>, so <c>queue.db</c> becomes <c>{instance}/data/queue.db</c>.
    /// The parent directory is created when needed.
    /// SQLite is single-node local disk only.
    /// </summary>
    public string? SqliteDatabasePath { get; set; }

    /// <summary>Optional pending-count threshold that marks <see cref="SqlQueueHealthCheck{T}"/> Degraded.</summary>
    public long? DegradedPendingCount { get; set; }

    /// <summary>Optional dead-letter threshold that marks <see cref="SqlQueueHealthCheck{T}"/> Degraded.</summary>
    public long? DegradedDeadLetterCount { get; set; }

    /// <summary>
    /// Optional maximum number of active (pending, delayed, and processing) items allowed in this queue.
    /// Null means unlimited with zero additional query overhead. When exceeded, enqueue throws <see cref="WorkerKit.Abstractions.Queues.WorkQueueFullException"/>.
    /// </summary>
    public long? MaxPendingItems { get; set; }
}
