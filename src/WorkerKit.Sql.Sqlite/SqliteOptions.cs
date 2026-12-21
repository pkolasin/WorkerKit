namespace WorkerKit.Sql.Sqlite;

/// <summary>
/// SQLite edge defaults applied when a WorkerKit connection opens.
/// SQLite is single-writer and is intended for a local disk on one node, not a shared network drive.
/// </summary>
public sealed class SqliteOptions
{
    /// <summary>When true, opens the database with <c>PRAGMA journal_mode = WAL</c>.</summary>
    /// <remarks>The initializer is <c>true</c>.</remarks>
    public bool EnableWal { get; set; } = true;

    /// <summary>Value written to <c>PRAGMA synchronous</c>.</summary>
    /// <remarks>The initializer is <c>NORMAL</c>.</remarks>
    public string SynchronousMode { get; set; } = "NORMAL";

    /// <summary>Milliseconds written to <c>PRAGMA busy_timeout</c>.</summary>
    /// <remarks>The initializer is <c>5000</c>.</remarks>
    public int BusyTimeoutMs { get; set; } = 5000;

    /// <summary>When true, opens the database with <c>PRAGMA foreign_keys = ON</c>.</summary>
    /// <remarks>The initializer is <c>true</c>.</remarks>
    public bool ForeignKeys { get; set; } = true;

    /// <summary>
    /// When true, write transactions take an in-process <see cref="SemaphoreSlim"/> so concurrent writers wait asynchronously instead of spinning in the SQLite busy handler.
    /// Readers still run concurrently in WAL mode. Multi-process access remains protected by WAL, <c>BEGIN IMMEDIATE</c>, and <c>busy_timeout</c>.
    /// </summary>
    /// <remarks>The initializer is <c>true</c>.</remarks>
    public bool SerializeInProcessWrites { get; set; } = true;
}
