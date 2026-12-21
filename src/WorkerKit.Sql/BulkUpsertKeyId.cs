namespace WorkerKit.Sql;

/// <summary>One staged key and the destination id that belongs to it.</summary>
/// <typeparam name="TKey">Key type.</typeparam>
public sealed class BulkUpsertKeyId<TKey>
{
    /// <summary>Stores <paramref name="key"/> and <paramref name="id"/>.</summary>
    /// <param name="key">Staged key.</param>
    /// <param name="id">Destination id, cast to <see cref="long"/>.</param>
    public BulkUpsertKeyId(TKey key, long id)
    {
        Key = key;
        Id = id;
    }

    /// <summary>Staged key.</summary>
    public TKey Key { get; }

    /// <summary>Destination id.</summary>
    public long Id { get; }
}
