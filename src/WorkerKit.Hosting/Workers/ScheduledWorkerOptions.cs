namespace WorkerKit.Hosting.Workers;

/// <summary>
/// Settings for one <see cref="ScheduledWorker"/>. Bind a named instance per worker: <c>Scheduled:{worker name}</c>.
/// </summary>
public sealed class ScheduledWorkerOptions
{
    /// <summary>Configuration section name. The value is <c>Scheduled</c>.</summary>
    public const string SectionName = "Scheduled";

    /// <summary>Cron expression. Required. Five fields unless <see cref="IncludeSeconds"/> is true.</summary>
    public string? Cron { get; set; }

    /// <summary>IANA or Windows time zone id that interprets <see cref="Cron"/>.</summary>
    /// <remarks>The initializer is <c>UTC</c>.</remarks>
    public string TimeZone { get; set; } = CronSchedule.DefaultTimeZoneId;

    /// <summary>When true, <see cref="Cron"/> includes a seconds field.</summary>
    public bool IncludeSeconds { get; set; }

    /// <summary>
    /// When false the hosted worker returns without registering a heartbeat.
    /// </summary>
    /// <remarks>The initializer is <see langword="true"/>.</remarks>
    public bool Enabled { get; set; } = true;

    /// <summary>When true, the hosted loop runs the first iteration immediately instead of waiting for the next occurrence.</summary>
    public bool RunOnStartup { get; set; }

    /// <summary>
    /// Parses <see cref="Cron"/>, <see cref="TimeZone"/>, and <see cref="IncludeSeconds"/> into a <see cref="CronSchedule"/>.
    /// </summary>
    /// <returns>The parsed schedule.</returns>
    /// <exception cref="ArgumentException"><see cref="Cron"/> is missing, or <see cref="TimeZone"/> is unknown.</exception>
    /// <exception cref="FormatException"><see cref="Cron"/> is not a valid cron expression.</exception>
    /// <exception cref="InvalidOperationException">The schedule has no next occurrence from the current UTC time.</exception>
    public CronSchedule BuildSchedule()
    {
        var schedule = CronSchedule.Parse(Cron ?? string.Empty, CronSchedule.ResolveTimeZone(TimeZone), IncludeSeconds);
        if (schedule.GetNextOccurrence(DateTimeOffset.UtcNow) is null)
        {
            throw new InvalidOperationException(
                $"Cron expression '{schedule.Expression}' has no next occurrence in time zone '{schedule.TimeZone.Id}'.");
        }

        return schedule;
    }
}
