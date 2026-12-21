namespace WorkerKit.Sql;

/// <summary>Thrown when a recorded migration checksum does not match the script that is about to run.</summary>
public sealed class SchemaMigrationChecksumException : InvalidOperationException
{
    /// <summary>Stores the schema, version, and the two checksums.</summary>
    /// <param name="schemaName">Logical schema name.</param>
    /// <param name="version">Migration version.</param>
    /// <param name="recordedChecksum">Checksum stored in the history table.</param>
    /// <param name="actualChecksum">Checksum computed from the supplied script.</param>
    public SchemaMigrationChecksumException(
        string schemaName,
        int version,
        string recordedChecksum,
        string actualChecksum)
        : base($"Schema '{schemaName}' migration {version} checksum mismatch. Recorded {recordedChecksum}, actual {actualChecksum}.")
    {
        SchemaName = schemaName;
        Version = version;
        RecordedChecksum = recordedChecksum;
        ActualChecksum = actualChecksum;
    }

    /// <summary>Logical schema name.</summary>
    public string SchemaName { get; }

    /// <summary>Migration version whose checksum did not match.</summary>
    public int Version { get; }

    /// <summary>Checksum stored in the history table.</summary>
    public string RecordedChecksum { get; }

    /// <summary>Checksum computed from the supplied script.</summary>
    public string ActualChecksum { get; }
}
