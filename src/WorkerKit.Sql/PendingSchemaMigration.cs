namespace WorkerKit.Sql;

/// <summary>One migration that has not been applied yet.</summary>
public sealed class PendingSchemaMigration
{
    /// <summary>Stores the pending version, name, and checksum.</summary>
    /// <param name="version">Migration version.</param>
    /// <param name="name">Optional migration name.</param>
    /// <param name="checksum">SHA-256 hex checksum of the normalized SQL.</param>
    /// <exception cref="ArgumentNullException"><paramref name="checksum"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="checksum"/> is empty.</exception>
    public PendingSchemaMigration(int version, string? name, string checksum)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(checksum);
        Version = version;
        Name = name;
        Checksum = checksum;
    }

    /// <summary>Migration version.</summary>
    public int Version { get; }

    /// <summary>Optional migration name.</summary>
    public string? Name { get; }

    /// <summary>SHA-256 hex checksum of the normalized SQL.</summary>
    public string Checksum { get; }
}
