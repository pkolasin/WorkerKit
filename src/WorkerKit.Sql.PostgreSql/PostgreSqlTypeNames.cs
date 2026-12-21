namespace WorkerKit.Sql.PostgreSql;

internal static class PostgreSqlTypeNames
{
    public static string Format(Type clrType)
    {
        ArgumentNullException.ThrowIfNull(clrType);
        var type = Nullable.GetUnderlyingType(clrType) ?? clrType;
        if (type == typeof(string))
        {
            return "text";
        }

        if (type == typeof(int))
        {
            return "integer";
        }

        if (type == typeof(long))
        {
            return "bigint";
        }

        if (type == typeof(short) || type == typeof(byte))
        {
            return "smallint";
        }

        if (type == typeof(bool))
        {
            return "boolean";
        }

        if (type == typeof(DateTime))
        {
            return "timestamp";
        }

        if (type == typeof(DateTimeOffset))
        {
            return "timestamptz";
        }

        if (type == typeof(DateOnly))
        {
            return "date";
        }

        if (type == typeof(Guid))
        {
            return "uuid";
        }

        if (type == typeof(decimal))
        {
            return "numeric";
        }

        if (type == typeof(double))
        {
            return "double precision";
        }

        if (type == typeof(float))
        {
            return "real";
        }

        if (type == typeof(byte[]))
        {
            return "bytea";
        }

        throw new ArgumentException(
            $"CLR type '{type.FullName}' has no temporary-table mapping. Supported types are string, integers, bool, DateTime, DateTimeOffset, DateOnly, Guid, decimal, double, float, and byte[].",
            nameof(clrType));
    }
}
