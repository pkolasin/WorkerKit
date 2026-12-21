namespace WorkerKit.Sql;

/// <summary>History table and lock settings for <see cref="SchemaMigrationRunner"/>.</summary>
public sealed class SchemaMigrationOptions
{
    /// <summary>Default history table name. The value is <c>worker_kit_schema_migration</c>.</summary>
    public const string DefaultHistoryTableName = "worker_kit_schema_migration";

    /// <summary>History table that stores one row per applied migration.</summary>
    /// <remarks>The initializer is <see cref="DefaultHistoryTableName"/>. A schema prefix is <c>schema.table</c>.</remarks>
    public string HistoryTableName { get; init; } = DefaultHistoryTableName;

    /// <summary>
    /// How long to wait for the schema lock.
    /// Null waits until the lock is granted.
    /// SQL Server passes the timeout to <c>sp_getapplock</c>.
    /// PostgreSQL polls <c>pg_try_advisory_xact_lock</c> until the timeout elapses.
    /// SQLite relies on <c>busy_timeout</c> and <c>BEGIN IMMEDIATE</c>.
    /// </summary>
    public TimeSpan? LockTimeout { get; init; }
}
