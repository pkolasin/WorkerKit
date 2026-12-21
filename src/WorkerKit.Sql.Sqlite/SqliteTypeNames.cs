namespace WorkerKit.Sql.Sqlite;

internal static class SqliteTypeNames
{
    public static string Format(Type clrType)
    {
        ArgumentNullException.ThrowIfNull(clrType);
        var type = Nullable.GetUnderlyingType(clrType) ?? clrType;
        if (type == typeof(string) || type == typeof(Guid) || type == typeof(DateTime)
            || type == typeof(DateTimeOffset) || type == typeof(DateOnly))
        {
            return "TEXT";
        }

        if (type == typeof(int) || type == typeof(long) || type == typeof(short)
            || type == typeof(byte) || type == typeof(bool))
        {
            return "INTEGER";
        }

        if (type == typeof(decimal) || type == typeof(double) || type == typeof(float))
        {
            return "REAL";
        }

        if (type == typeof(byte[]))
        {
            return "BLOB";
        }

        throw new ArgumentException(
            $"CLR type '{type.FullName}' has no temporary-table mapping. Supported types are string, integers, bool, DateTime, DateTimeOffset, DateOnly, Guid, decimal, double, float, and byte[].",
            nameof(clrType));
    }
}
