using NpgsqlTypes;

namespace WorkerKit.Sql.PostgreSql;

/// <summary>
/// Maps a staging column onto the PostgreSQL binary <c>COPY</c> type and converts the CLR value when the two differ slightly.
/// When <see cref="BulkColumn{T}.SqlType"/> is omitted, the binary type matches <see cref="PostgreSqlTypeNames.Format"/>.
/// </summary>
internal static class NpgsqlCopyMapping
{
    /// <summary>Resolves the binary COPY type for one column value.</summary>
    /// <param name="sqlType">Optional provider SQL type from the column map.</param>
    /// <param name="value">Non-null CLR value that will be written.</param>
    /// <returns>The <see cref="NpgsqlDbType"/> that matches the temporary-table column.</returns>
    public static NpgsqlDbType ResolveDbType(string? sqlType, object value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (TryMapSqlType(sqlType, out var mapped))
        {
            return mapped;
        }

        return MapClrType(value.GetType());
    }

    /// <summary>Converts <paramref name="value"/> so it can be written as <paramref name="dbType"/>.</summary>
    /// <param name="value">Non-null CLR value.</param>
    /// <param name="dbType">Resolved binary COPY type.</param>
    /// <returns>The value to pass to <c>NpgsqlBinaryImporter.WriteAsync</c>.</returns>
    public static object ConvertValue(object value, NpgsqlDbType dbType)
    {
        ArgumentNullException.ThrowIfNull(value);
        switch (value)
        {
            case DateTime instant:
                return ConvertDateTime(instant, dbType);
            case DateTimeOffset instant:
                return ConvertDateTimeOffset(instant, dbType);
            case byte number when dbType == NpgsqlDbType.Smallint:
                return (short)number;
            case string text when dbType == NpgsqlDbType.Uuid:
                return Guid.Parse(text);
            default:
                return value;
        }
    }

    /// <summary>Maps a provider SQL type name onto <see cref="NpgsqlDbType"/>.</summary>
    /// <param name="sqlType">SQL type, optionally with a length or precision suffix.</param>
    /// <param name="dbType">The mapped type when the name is recognized.</param>
    /// <returns>True when <paramref name="sqlType"/> names a known PostgreSQL type.</returns>
    public static bool TryMapSqlType(string? sqlType, out NpgsqlDbType dbType)
    {
        dbType = default;
        if (string.IsNullOrWhiteSpace(sqlType))
        {
            return false;
        }

        var name = NormalizeSqlType(sqlType);
        switch (name)
        {
            case "timestamptz":
            case "timestamp with time zone":
                dbType = NpgsqlDbType.TimestampTz;
                return true;
            case "timestamp":
            case "timestamp without time zone":
                dbType = NpgsqlDbType.Timestamp;
                return true;
            case "date":
                dbType = NpgsqlDbType.Date;
                return true;
            case "jsonb":
                dbType = NpgsqlDbType.Jsonb;
                return true;
            case "json":
                dbType = NpgsqlDbType.Json;
                return true;
            case "char":
            case "character":
            case "bpchar":
                dbType = NpgsqlDbType.Char;
                return true;
            case "varchar":
            case "character varying":
                dbType = NpgsqlDbType.Varchar;
                return true;
            case "text":
                dbType = NpgsqlDbType.Text;
                return true;
            case "citext":
                dbType = NpgsqlDbType.Citext;
                return true;
            case "xml":
                dbType = NpgsqlDbType.Xml;
                return true;
            case "uuid":
                dbType = NpgsqlDbType.Uuid;
                return true;
            case "bytea":
                dbType = NpgsqlDbType.Bytea;
                return true;
            case "numeric":
            case "decimal":
                dbType = NpgsqlDbType.Numeric;
                return true;
            case "smallint":
            case "int2":
                dbType = NpgsqlDbType.Smallint;
                return true;
            case "integer":
            case "int":
            case "int4":
                dbType = NpgsqlDbType.Integer;
                return true;
            case "bigint":
            case "int8":
                dbType = NpgsqlDbType.Bigint;
                return true;
            case "real":
            case "float4":
                dbType = NpgsqlDbType.Real;
                return true;
            case "double precision":
            case "float8":
                dbType = NpgsqlDbType.Double;
                return true;
            case "boolean":
            case "bool":
                dbType = NpgsqlDbType.Boolean;
                return true;
            default:
                return false;
        }
    }

    /// <summary>Maps a CLR type onto the same binary COPY type as <see cref="PostgreSqlTypeNames.Format"/>.</summary>
    /// <param name="clrType">CLR type of the value.</param>
    /// <returns>The default binary COPY type.</returns>
    public static NpgsqlDbType MapClrType(Type clrType)
    {
        ArgumentNullException.ThrowIfNull(clrType);
        var type = Nullable.GetUnderlyingType(clrType) ?? clrType;
        if (type == typeof(string))
        {
            return NpgsqlDbType.Text;
        }

        if (type == typeof(int))
        {
            return NpgsqlDbType.Integer;
        }

        if (type == typeof(long))
        {
            return NpgsqlDbType.Bigint;
        }

        if (type == typeof(short) || type == typeof(byte))
        {
            return NpgsqlDbType.Smallint;
        }

        if (type == typeof(bool))
        {
            return NpgsqlDbType.Boolean;
        }

        if (type == typeof(DateTime))
        {
            return NpgsqlDbType.Timestamp;
        }

        if (type == typeof(DateTimeOffset))
        {
            return NpgsqlDbType.TimestampTz;
        }

        if (type == typeof(DateOnly))
        {
            return NpgsqlDbType.Date;
        }

        if (type == typeof(Guid))
        {
            return NpgsqlDbType.Uuid;
        }

        if (type == typeof(decimal))
        {
            return NpgsqlDbType.Numeric;
        }

        if (type == typeof(double))
        {
            return NpgsqlDbType.Double;
        }

        if (type == typeof(float))
        {
            return NpgsqlDbType.Real;
        }

        if (type == typeof(byte[]))
        {
            return NpgsqlDbType.Bytea;
        }

        throw new InvalidOperationException($"Cannot copy a value of type '{type.FullName}'.");
    }

    internal static string NormalizeSqlType(string sqlType)
    {
        var trimmed = sqlType.Trim();
        var suffix = trimmed.IndexOf('(');
        if (suffix >= 0)
        {
            trimmed = trimmed[..suffix].Trim();
        }

        return trimmed.ToLowerInvariant();
    }

    private static object ConvertDateTime(DateTime instant, NpgsqlDbType dbType)
    {
        if (dbType == NpgsqlDbType.Date)
        {
            return DateOnly.FromDateTime(instant);
        }

        if (dbType == NpgsqlDbType.TimestampTz)
        {
            if (instant.Kind == DateTimeKind.Unspecified)
            {
                return DateTime.SpecifyKind(instant, DateTimeKind.Utc);
            }

            if (instant.Kind == DateTimeKind.Local)
            {
                return instant.ToUniversalTime();
            }

            return instant;
        }

        if (dbType == NpgsqlDbType.Timestamp)
        {
            if (instant.Kind == DateTimeKind.Utc)
            {
                return DateTime.SpecifyKind(instant, DateTimeKind.Unspecified);
            }

            if (instant.Kind == DateTimeKind.Local)
            {
                return DateTime.SpecifyKind(instant.ToUniversalTime(), DateTimeKind.Unspecified);
            }

            return instant;
        }

        return instant;
    }

    private static object ConvertDateTimeOffset(DateTimeOffset instant, NpgsqlDbType dbType)
    {
        if (dbType == NpgsqlDbType.Date)
        {
            return DateOnly.FromDateTime(instant.UtcDateTime);
        }

        if (dbType == NpgsqlDbType.TimestampTz)
        {
            return instant.ToUniversalTime();
        }

        if (dbType == NpgsqlDbType.Timestamp)
        {
            return DateTime.SpecifyKind(instant.UtcDateTime, DateTimeKind.Unspecified);
        }

        return instant;
    }
}
