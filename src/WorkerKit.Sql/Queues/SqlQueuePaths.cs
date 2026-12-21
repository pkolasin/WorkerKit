using WorkerKit.Abstractions.Instances;

namespace WorkerKit.Sql.Queues;

/// <summary>Resolves the SQLite edge database path for <see cref="SqlQueueOptions.SqliteDatabasePath"/>.</summary>
public static class SqlQueuePaths
{
    /// <summary>
    /// Resolves <paramref name="sqliteDatabasePath"/>.
    /// An absolute path is normalized. A relative path is combined with <see cref="IInstanceContext.DataDirectory"/> when <paramref name="instance"/> is set, otherwise with the current directory.
    /// </summary>
    /// <param name="sqliteDatabasePath">File name or path, for example <c>queue.db</c>.</param>
    /// <param name="instance">Instance whose <see cref="IInstanceContext.DataDirectory"/> holds relative files. Null falls back to the current directory.</param>
    /// <returns>The absolute database path.</returns>
    /// <exception cref="ArgumentException"><paramref name="sqliteDatabasePath"/> is empty or white space.</exception>
    public static string ResolveSqliteDatabasePath(string sqliteDatabasePath, IInstanceContext? instance)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sqliteDatabasePath);
        var trimmed = sqliteDatabasePath.Trim();
        if (Path.IsPathRooted(trimmed))
        {
            return Path.GetFullPath(trimmed);
        }

        var root = instance?.DataDirectory;
        if (string.IsNullOrWhiteSpace(root))
        {
            root = Directory.GetCurrentDirectory();
        }

        return Path.GetFullPath(Path.Combine(root, trimmed));
    }
}
