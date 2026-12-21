namespace WorkerKit.Sql;

/// <summary>How <see cref="IWorkerKitBulkCopy"/> treats a staged key that already exists.</summary>
public enum BulkUpsertMode
{
    /// <summary>Insert keys that are missing. Existing rows are left unchanged.</summary>
    InsertMissing = 0,

    /// <summary>Insert missing keys and update matched rows from the staged values.</summary>
    UpdateMatched = 1,
}
