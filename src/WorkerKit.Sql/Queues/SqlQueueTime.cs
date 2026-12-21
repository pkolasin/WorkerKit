using System.Globalization;

namespace WorkerKit.Sql.Queues;

internal static class SqlQueueTime
{
    public const string SqliteFormat = "yyyy-MM-dd HH:mm:ss.fff";

    public static object Bind(IWorkerKitSqlDialect dialect, DateTimeOffset value)
    {
        var utc = value.ToUniversalTime().UtcDateTime;
        if (dialect.Provider == WorkerKitSqlProvider.Sqlite)
        {
            return utc.ToString(SqliteFormat, CultureInfo.InvariantCulture);
        }

        return utc;
    }

    public static DateTimeOffset Read(object? value)
    {
        if (value is null or DBNull)
        {
            throw new InvalidOperationException("A queue timestamp was null.");
        }

        switch (value)
        {
            case DateTimeOffset offset:
                return offset.ToUniversalTime();
            case DateTime dateTime:
                var utc = dateTime.Kind == DateTimeKind.Unspecified
                    ? DateTime.SpecifyKind(dateTime, DateTimeKind.Utc)
                    : dateTime.ToUniversalTime();
                return new DateTimeOffset(utc);
            case string text:
                if (DateTime.TryParseExact(
                        text,
                        SqliteFormat,
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                        out var exact))
                {
                    return new DateTimeOffset(exact, TimeSpan.Zero);
                }

                return DateTimeOffset.Parse(
                    text,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
            default:
                throw new InvalidOperationException("Unsupported queue timestamp type " + value.GetType().FullName + ".");
        }
    }
}
