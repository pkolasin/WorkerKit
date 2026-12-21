using Cronos;

namespace WorkerKit.Hosting.Workers;

/// <summary>
/// Immutable cron schedule. Parsing and next-occurrence math stay on this type so a connector
/// does not take a dependency on Cronos types.
/// </summary>
/// <remarks>
/// Five-field expressions omit seconds. Six-field expressions include seconds when
/// <see cref="IncludeSeconds"/> is true. Next occurrences use <see cref="TimeZone"/>,
/// including daylight-saving spring-forward and fall-back transitions.
/// </remarks>
public sealed class CronSchedule
{
    /// <summary>Time zone id used when a caller omits a zone. The value is <c>UTC</c>.</summary>
    public const string DefaultTimeZoneId = "UTC";

    private readonly CronExpression _expression;

    private CronSchedule(string expression, CronExpression parsed, TimeZoneInfo timeZone, bool includeSeconds)
    {
        Expression = expression;
        _expression = parsed;
        TimeZone = timeZone;
        IncludeSeconds = includeSeconds;
    }

    /// <summary>Cron text passed to <see cref="Parse(string, TimeZoneInfo?, bool)"/>.</summary>
    public string Expression { get; }

    /// <summary>Time zone that interprets the cron fields. The default is <see cref="TimeZoneInfo.Utc"/>.</summary>
    public TimeZoneInfo TimeZone { get; }

    /// <summary>True when <see cref="Expression"/> includes a seconds field.</summary>
    public bool IncludeSeconds { get; }

    /// <summary>
    /// Parses <paramref name="expression"/> in <paramref name="timeZone"/>.
    /// A null <paramref name="timeZone"/> selects <see cref="TimeZoneInfo.Utc"/>.
    /// </summary>
    /// <param name="expression">Five-field cron, or six-field cron when <paramref name="includeSeconds"/> is true.</param>
    /// <param name="timeZone">Zone that interprets the fields. Null selects UTC.</param>
    /// <param name="includeSeconds">True to parse a seconds field. The default is false.</param>
    /// <returns>The parsed schedule.</returns>
    /// <exception cref="ArgumentException"><paramref name="expression"/> is null, empty, or whitespace.</exception>
    /// <exception cref="FormatException"><paramref name="expression"/> is not a valid cron expression for the selected field count.</exception>
    public static CronSchedule Parse(string expression, TimeZoneInfo? timeZone = null, bool includeSeconds = false)
    {
        if (string.IsNullOrWhiteSpace(expression))
        {
            throw new ArgumentException("Cron expression is required.", nameof(expression));
        }

        var zone = timeZone ?? TimeZoneInfo.Utc;
        var trimmed = expression.Trim();
        try
        {
            var parsed = CronExpression.Parse(trimmed, includeSeconds ? CronFormat.IncludeSeconds : CronFormat.Standard);
            return new CronSchedule(trimmed, parsed, zone, includeSeconds);
        }
        catch (CronFormatException exception)
        {
            throw new FormatException(
                $"Cron expression '{trimmed}' is invalid: {exception.Message}",
                exception);
        }
    }

    /// <summary>
    /// Tries to parse <paramref name="expression"/>. Returns false for a missing or invalid expression
    /// and does not throw.
    /// </summary>
    /// <param name="expression">Cron text. Null or whitespace fails.</param>
    /// <param name="schedule">The parsed schedule, or null when parsing fails.</param>
    /// <param name="timeZone">Zone that interprets the fields. Null selects UTC.</param>
    /// <param name="includeSeconds">True to parse a seconds field. The default is false.</param>
    /// <returns>True when <paramref name="schedule"/> was assigned.</returns>
    public static bool TryParse(
        string? expression,
        out CronSchedule? schedule,
        TimeZoneInfo? timeZone = null,
        bool includeSeconds = false) =>
        TryParse(expression, timeZone, includeSeconds, out schedule, out _);

    internal static bool TryParse(
        string? expression,
        TimeZoneInfo? timeZone,
        bool includeSeconds,
        out CronSchedule? schedule,
        out string? error)
    {
        schedule = null;
        if (string.IsNullOrWhiteSpace(expression))
        {
            error = "Cron expression is required.";
            return false;
        }

        try
        {
            schedule = Parse(expression, timeZone, includeSeconds);
            error = null;
            return true;
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException)
        {
            error = exception.Message;
            return false;
        }
    }

    /// <summary>
    /// Resolves <paramref name="timeZoneId"/> with <see cref="TimeZoneInfo.FindSystemTimeZoneById"/>.
    /// IANA and Windows ids both work on .NET 8 and .NET 10. Null or whitespace selects UTC.
    /// </summary>
    /// <param name="timeZoneId">IANA or Windows time zone id. Null or whitespace selects UTC.</param>
    /// <returns>The resolved time zone.</returns>
    /// <exception cref="ArgumentException"><paramref name="timeZoneId"/> is unknown or invalid on this machine.</exception>
    public static TimeZoneInfo ResolveTimeZone(string? timeZoneId)
    {
        if (string.IsNullOrWhiteSpace(timeZoneId)
            || timeZoneId.Equals(DefaultTimeZoneId, StringComparison.OrdinalIgnoreCase)
            || timeZoneId.Equals("Etc/UTC", StringComparison.OrdinalIgnoreCase)
            || timeZoneId.Equals("GMT", StringComparison.OrdinalIgnoreCase))
        {
            return TimeZoneInfo.Utc;
        }

        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId.Trim());
        }
        catch (TimeZoneNotFoundException exception)
        {
            throw new ArgumentException($"Unknown time zone '{timeZoneId.Trim()}'.", nameof(timeZoneId), exception);
        }
        catch (InvalidTimeZoneException exception)
        {
            throw new ArgumentException($"Time zone '{timeZoneId.Trim()}' is invalid.", nameof(timeZoneId), exception);
        }
    }

    /// <summary>
    /// Tries to resolve <paramref name="timeZoneId"/>. Returns false for an unknown or invalid id
    /// and does not throw.
    /// </summary>
    /// <param name="timeZoneId">IANA or Windows time zone id. Null or whitespace selects UTC.</param>
    /// <param name="timeZone">The resolved zone, or null when resolution fails.</param>
    /// <param name="error">Failure text, or null when resolution succeeds.</param>
    /// <returns>True when <paramref name="timeZone"/> was assigned.</returns>
    public static bool TryResolveTimeZone(string? timeZoneId, out TimeZoneInfo? timeZone, out string? error)
    {
        try
        {
            timeZone = ResolveTimeZone(timeZoneId);
            error = null;
            return true;
        }
        catch (ArgumentException exception)
        {
            timeZone = null;
            error = exception.Message;
            return false;
        }
    }

    /// <summary>
    /// Next occurrence of this schedule after <paramref name="fromUtc"/>, or at that instant when
    /// <paramref name="inclusive"/> is true and the instant matches.
    /// </summary>
    /// <param name="fromUtc">Instant to search from. The offset is preserved by the underlying cron math.</param>
    /// <param name="inclusive">True to return <paramref name="fromUtc"/> when it is itself an occurrence.</param>
    /// <returns>The next occurrence, or null when the schedule has no later occurrence.</returns>
    /// <remarks>
    /// Daylight-saving spring-forward skips a local time that does not exist.
    /// Fall-back can produce two occurrences of an ambiguous local time.
    /// </remarks>
    public DateTimeOffset? GetNextOccurrence(DateTimeOffset fromUtc, bool inclusive = false) =>
        _expression.GetNextOccurrence(fromUtc, TimeZone, inclusive);
}
