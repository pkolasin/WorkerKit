namespace WorkerKit.Sql;

/// <summary>Provider options for a bulk stage write and the statements that follow it.</summary>
public sealed class BulkCopyOptions
{
    /// <summary>When true, SQL Server <c>SqlBulkCopy</c> keeps null values. Other providers ignore this flag.</summary>
    public bool KeepNulls { get; init; }

    /// <summary>When true, SQL Server <c>SqlBulkCopy</c> takes a table lock. Other providers ignore this flag. The initializer is true.</summary>
    public bool TableLock { get; init; } = true;

    /// <summary>Command timeout in seconds. Zero means no timeout. The initializer is 0.</summary>
    public int CommandTimeoutSeconds { get; init; }
}
