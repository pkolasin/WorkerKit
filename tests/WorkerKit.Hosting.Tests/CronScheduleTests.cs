using WorkerKit.Hosting.Workers;

namespace WorkerKit.Hosting.Tests;

public sealed class CronScheduleTests
{
    [Fact]
    public void Parse_five_field_utc_finds_the_next_daily_occurrence()
    {
        var schedule = CronSchedule.Parse("0 3 * * *");

        Assert.Equal("0 3 * * *", schedule.Expression);
        Assert.Equal(TimeZoneInfo.Utc, schedule.TimeZone);
        Assert.False(schedule.IncludeSeconds);
        Assert.Equal(
            new DateTimeOffset(2026, 1, 2, 3, 0, 0, TimeSpan.Zero),
            schedule.GetNextOccurrence(new DateTimeOffset(2026, 1, 2, 2, 0, 0, TimeSpan.Zero)));
        Assert.Equal(
            new DateTimeOffset(2026, 1, 3, 3, 0, 0, TimeSpan.Zero),
            schedule.GetNextOccurrence(new DateTimeOffset(2026, 1, 2, 3, 0, 0, TimeSpan.Zero)));
        Assert.Equal(
            new DateTimeOffset(2026, 1, 2, 3, 0, 0, TimeSpan.Zero),
            schedule.GetNextOccurrence(new DateTimeOffset(2026, 1, 2, 3, 0, 0, TimeSpan.Zero), inclusive: true));
    }

    [Fact]
    public void Parse_six_field_honors_seconds()
    {
        var schedule = CronSchedule.Parse("15 0 3 * * *", includeSeconds: true);

        Assert.True(schedule.IncludeSeconds);
        Assert.Equal(
            new DateTimeOffset(2026, 1, 2, 3, 0, 15, TimeSpan.Zero),
            schedule.GetNextOccurrence(new DateTimeOffset(2026, 1, 2, 3, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void Parse_rejects_missing_and_invalid_expressions()
    {
        var missing = Assert.Throws<ArgumentException>(() => CronSchedule.Parse("  "));
        Assert.Contains("required", missing.Message, StringComparison.OrdinalIgnoreCase);

        var invalid = Assert.Throws<FormatException>(() => CronSchedule.Parse("not a cron"));
        Assert.Contains("invalid", invalid.Message, StringComparison.OrdinalIgnoreCase);

        Assert.False(CronSchedule.TryParse(null, out var schedule));
        Assert.Null(schedule);
        Assert.False(CronSchedule.TryParse("not a cron", out schedule));
        Assert.Null(schedule);
    }

    [Fact]
    public void ResolveTimeZone_accepts_utc_and_iana_ids_and_rejects_unknown_ids()
    {
        Assert.Equal(TimeZoneInfo.Utc, CronSchedule.ResolveTimeZone(null));
        Assert.Equal(TimeZoneInfo.Utc, CronSchedule.ResolveTimeZone("UTC"));
        Assert.Equal("Europe/Prague", CronSchedule.ResolveTimeZone("Europe/Prague").Id);

        var unknown = Assert.Throws<ArgumentException>(() => CronSchedule.ResolveTimeZone("Not/AZone"));
        Assert.Contains("Unknown time zone", unknown.Message, StringComparison.Ordinal);
        Assert.False(CronSchedule.TryResolveTimeZone("Not/AZone", out var zone, out var error));
        Assert.Null(zone);
        Assert.Contains("Unknown time zone", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Spring_forward_in_Europe_Prague_skips_the_missing_hour()
    {
        var prague = CronSchedule.ResolveTimeZone("Europe/Prague");
        var hourly = CronSchedule.Parse("0 * * * *", prague);
        var skipped = CronSchedule.Parse("30 2 * * *", prague);

        Assert.Equal(
            new DateTimeOffset(2026, 3, 29, 1, 0, 0, TimeSpan.FromHours(1)),
            hourly.GetNextOccurrence(new DateTimeOffset(2026, 3, 28, 23, 0, 0, TimeSpan.Zero)));
        Assert.Equal(
            new DateTimeOffset(2026, 3, 29, 3, 0, 0, TimeSpan.FromHours(2)),
            hourly.GetNextOccurrence(new DateTimeOffset(2026, 3, 29, 1, 0, 0, TimeSpan.FromHours(1))));
        Assert.Equal(
            new DateTimeOffset(2026, 3, 29, 3, 0, 0, TimeSpan.FromHours(2)),
            skipped.GetNextOccurrence(new DateTimeOffset(2026, 3, 29, 0, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void Fall_back_in_Europe_Prague_repeats_the_ambiguous_hour()
    {
        var prague = CronSchedule.ResolveTimeZone("Europe/Prague");
        var hourly = CronSchedule.Parse("0 * * * *", prague);

        var firstTwo = hourly.GetNextOccurrence(new DateTimeOffset(2026, 10, 25, 1, 0, 0, TimeSpan.FromHours(2)));
        var secondTwo = hourly.GetNextOccurrence(firstTwo!.Value);

        Assert.Equal(new DateTimeOffset(2026, 10, 25, 2, 0, 0, TimeSpan.FromHours(2)), firstTwo);
        Assert.Equal(new DateTimeOffset(2026, 10, 25, 2, 0, 0, TimeSpan.FromHours(1)), secondTwo);
        Assert.Equal(
            new DateTimeOffset(2026, 10, 25, 3, 0, 0, TimeSpan.FromHours(1)),
            hourly.GetNextOccurrence(secondTwo!.Value));
    }

    [Fact]
    public void Unreachable_february_30_has_no_next_occurrence()
    {
        var schedule = CronSchedule.Parse("0 0 30 2 *");
        Assert.Null(schedule.GetNextOccurrence(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)));
    }
}
