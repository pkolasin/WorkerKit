using WorkerKit.Hosting.Workers;

namespace WorkerKit.Hosting.Validation;

/// <summary>
/// Checks that <see cref="ScheduledWorkerOptions.Cron"/> parses, <see cref="ScheduledWorkerOptions.TimeZone"/> resolves,
/// and the schedule has a next occurrence.
/// </summary>
public sealed class ScheduledWorkerOptionsValidator : IValidateOptions<ScheduledWorkerOptions>
{
    /// <summary>
    /// Requires a non-empty cron expression that <see cref="CronSchedule.TryParse(string?, out CronSchedule?, TimeZoneInfo?, bool)"/> accepts,
    /// a time zone that <see cref="CronSchedule.TryResolveTimeZone"/> accepts, and a next occurrence from the current UTC time.
    /// </summary>
    /// <param name="name">Named-options name. An empty name uses <see cref="ScheduledWorkerOptions.SectionName"/> in failure text.</param>
    /// <param name="options">Options to check.</param>
    /// <returns>Success, or the collected failures.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is null.</exception>
    public ValidateOptionsResult Validate(string? name, ScheduledWorkerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var prefix = string.IsNullOrEmpty(name) ? ScheduledWorkerOptions.SectionName : $"{ScheduledWorkerOptions.SectionName}:{name}";
        var errors = new List<string>();

        if (!CronSchedule.TryResolveTimeZone(options.TimeZone, out var timeZone, out var timeZoneError))
        {
            errors.Add($"{prefix}:TimeZone {timeZoneError}");
        }

        if (string.IsNullOrWhiteSpace(options.Cron))
        {
            errors.Add($"{prefix}:Cron is required.");
        }
        else if (timeZone is not null)
        {
            if (!CronSchedule.TryParse(options.Cron, timeZone, options.IncludeSeconds, out var schedule, out var cronError)
                || schedule is null)
            {
                errors.Add($"{prefix}:Cron {cronError}");
            }
            else if (schedule.GetNextOccurrence(DateTimeOffset.UtcNow) is null)
            {
                errors.Add($"{prefix}:Cron '{schedule.Expression}' has no next occurrence in time zone '{schedule.TimeZone.Id}'.");
            }
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
