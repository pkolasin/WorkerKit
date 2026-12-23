using ExampleHost.Workers;
using Microsoft.Extensions.Options;
using WorkerKit.Hosting.DependencyInjection;
using WorkerKit.Hosting.Workers;

namespace ExampleHost.Composition;

internal static class ExampleScheduledWorkers
{
    public static IHostApplicationBuilder AddExampleScheduledWorkers(this IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddScheduledWorker<DailyForecastSummaryWorker>(DailyForecastSummaryWorker.WorkerNameValue);
        builder.AddScheduledWorker<DataCleanupWorker>(DataCleanupWorker.WorkerNameValue);
        builder.Services.PostConfigure<ScheduledWorkerOptions>(
            DailyForecastSummaryWorker.WorkerNameValue,
            options => ApplyDefaults(
                options,
                DailyForecastSummaryWorker.DefaultCron,
                DailyForecastSummaryWorker.DefaultTimeZoneId));
        builder.Services.PostConfigure<ScheduledWorkerOptions>(
            DataCleanupWorker.WorkerNameValue,
            options => ApplyDefaults(
                options,
                DataCleanupWorker.DefaultCron,
                DataCleanupWorker.DefaultTimeZoneId));
        return builder;
    }

    private static void ApplyDefaults(ScheduledWorkerOptions options, string cron, string timeZone)
    {
        if (!string.IsNullOrWhiteSpace(options.Cron))
        {
            return;
        }

        options.Cron = cron;
        options.TimeZone = timeZone;
        options.IncludeSeconds = false;
        options.Enabled = true;
        options.RunOnStartup = false;
    }
}
