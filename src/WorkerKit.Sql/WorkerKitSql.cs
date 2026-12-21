namespace WorkerKit.Sql;

/// <summary>Parses <c>Data:Provider</c> without reading configuration at registration.</summary>
public static class WorkerKitSql
{
    /// <summary>
    /// Parses <paramref name="provider"/>.
    /// Accepted values are <c>SqlServer</c>, <c>PostgreSQL</c>, <c>Postgres</c>, <c>Sqlite</c>, and <c>SQLite</c>. Comparison is case-insensitive.
    /// </summary>
    /// <param name="provider">Value of <c>Data:Provider</c>.</param>
    /// <param name="parsed">The provider when this method returns true.</param>
    /// <returns>True when <paramref name="provider"/> names SQL Server, PostgreSQL, or SQLite.</returns>
    public static bool TryParseProvider(string? provider, out WorkerKitSqlProvider parsed)
    {
        var value = provider?.Trim() ?? "";
        if (value.Equals(DataOptions.SqlServerProvider, StringComparison.OrdinalIgnoreCase))
        {
            parsed = WorkerKitSqlProvider.SqlServer;
            return true;
        }

        if (value.Equals(DataOptions.PostgreSqlProvider, StringComparison.OrdinalIgnoreCase)
            || value.Equals("Postgres", StringComparison.OrdinalIgnoreCase))
        {
            parsed = WorkerKitSqlProvider.PostgreSql;
            return true;
        }

        if (value.Equals(DataOptions.SqliteProvider, StringComparison.OrdinalIgnoreCase)
            || value.Equals("SQLite", StringComparison.OrdinalIgnoreCase))
        {
            parsed = WorkerKitSqlProvider.Sqlite;
            return true;
        }

        parsed = default;
        return false;
    }
}
