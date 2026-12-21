namespace WorkerKit.Sql.SqlServer;

internal static class SqlServerTypeNames
{
    public static string Format(Type clrType)
    {
        ArgumentNullException.ThrowIfNull(clrType);
        var type = Nullable.GetUnderlyingType(clrType) ?? clrType;
        if (type == typeof(string))
        {
            return "nvarchar(max)";
        }

        if (type == typeof(int))
        {
            return "int";
        }

        if (type == typeof(long))
        {
            return "bigint";
        }

        if (type == typeof(short))
        {
            return "smallint";
        }

        if (type == typeof(byte))
        {
            return "tinyint";
        }

        if (type == typeof(bool))
        {
            return "bit";
        }

        if (type == typeof(DateTime))
        {
            return "datetime2";
        }

        if (type == typeof(DateTimeOffset))
        {
            return "datetimeoffset";
        }

        if (type == typeof(DateOnly))
        {
            return "date";
        }

        if (type == typeof(Guid))
        {
            return "uniqueidentifier";
        }

        if (type == typeof(decimal))
        {
            return "decimal(38, 12)";
        }

        if (type == typeof(double))
        {
            return "float";
        }

        if (type == typeof(float))
        {
            return "real";
        }

        if (type == typeof(byte[]))
        {
            return "varbinary(max)";
        }

        throw new ArgumentException(
            $"CLR type '{type.FullName}' has no temporary-table mapping. Supported types are string, integers, bool, DateTime, DateTimeOffset, DateOnly, Guid, decimal, double, float, and byte[].",
            nameof(clrType));
    }
}
