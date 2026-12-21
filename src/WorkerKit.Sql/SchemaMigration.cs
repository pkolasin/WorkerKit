using System.Security.Cryptography;
using System.Text;

namespace WorkerKit.Sql;

/// <summary>One forward schema change. Versions start at 1 and are applied in order.</summary>
public sealed class SchemaMigration
{
    /// <summary>Stores <paramref name="version"/> and <paramref name="sql"/>.</summary>
    /// <param name="version">Version number. It is greater than zero.</param>
    /// <param name="sql">Provider SQL. SQL Server scripts may separate batches with a line that is <c>GO</c>.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="version"/> is less than 1.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="sql"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="sql"/> is empty or white space.</exception>
    public SchemaMigration(int version, string sql)
        : this(version, sql, name: null, transactional: true)
    {
    }

    /// <summary>Stores <paramref name="version"/>, <paramref name="sql"/>, an optional name, and whether the script runs in a transaction.</summary>
    /// <param name="version">Version number. It is greater than zero.</param>
    /// <param name="sql">Provider SQL. SQL Server scripts may separate batches with a line that is <c>GO</c>.</param>
    /// <param name="name">Optional migration name stored in the history table.</param>
    /// <param name="transactional">When false, the runner executes the script outside a transaction. Caller-transaction migrate rejects that script.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="version"/> is less than 1.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="sql"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="sql"/> is empty or white space.</exception>
    public SchemaMigration(int version, string sql, string? name, bool transactional)
    {
        if (version < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(version), "Schema version must be at least 1.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        Version = version;
        Sql = sql;
        Name = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        Transactional = transactional;
        Checksum = ComputeChecksum(sql);
    }

    /// <summary>Version number stored after the script succeeds.</summary>
    public int Version { get; }

    /// <summary>SQL applied while the schema lock is held.</summary>
    public string Sql { get; }

    /// <summary>Optional migration name stored in the history table.</summary>
    public string? Name { get; }

    /// <summary>When false, the runner executes this script outside a transaction.</summary>
    public bool Transactional { get; }

    /// <summary>SHA-256 hex checksum of the normalized SQL.</summary>
    public string Checksum { get; }

    /// <summary>
    /// Computes the deterministic checksum of <paramref name="sql"/>.
    /// <c>\r\n</c> is normalized to <c>\n</c> and the text is trimmed before hashing.
    /// </summary>
    /// <param name="sql">Migration SQL.</param>
    /// <returns>Lowercase SHA-256 hex.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="sql"/> is null.</exception>
    public static string ComputeChecksum(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);
        var normalized = sql.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
