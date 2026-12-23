using System.Globalization;
using Microsoft.Extensions.Options;
using WorkerKit.Abstractions.Instances;
using WorkerKit.Hosting.Workers;
using WorkerKit.Samples.OpenMeteo;

namespace ExampleHost.Workers;

/// <summary>
/// Writes one Open-Meteo summary file each morning. Missing coordinates skip the network call.
/// </summary>
public sealed class DailyForecastSummaryWorker : ScheduledWorker
{
    public const string WorkerNameValue = "forecast-summary";
    public const string DefaultCron = "0 7 * * *";
    public const string DefaultTimeZoneId = "Europe/Prague";

    private readonly IOptionsMonitor<ScheduledWorkerOptions> _scheduleOptions;
    private readonly IOptionsMonitor<OpenMeteoOptions> _openMeteo;
    private readonly IInstanceContext _instance;

    public DailyForecastSummaryWorker(
        WorkerContext context,
        IOptionsMonitor<ScheduledWorkerOptions> scheduleOptions,
        IOptionsMonitor<OpenMeteoOptions> openMeteo,
        IInstanceContext instance)
        : base(context)
    {
        ArgumentNullException.ThrowIfNull(scheduleOptions);
        ArgumentNullException.ThrowIfNull(openMeteo);
        ArgumentNullException.ThrowIfNull(instance);
        _scheduleOptions = scheduleOptions;
        _openMeteo = openMeteo;
        _instance = instance;
    }

    protected override string WorkerName => WorkerNameValue;

    protected override CronSchedule Schedule
    {
        get
        {
            var options = _scheduleOptions.Get(WorkerName);
            if (string.IsNullOrWhiteSpace(options.Cron))
            {
                return CronSchedule.Parse(DefaultCron, CronSchedule.ResolveTimeZone(DefaultTimeZoneId));
            }

            return options.BuildSchedule();
        }
    }

    protected override bool IsEnabled => _scheduleOptions.Get(WorkerName).Enabled;

    protected override bool RunOnStartup => _scheduleOptions.Get(WorkerName).RunOnStartup;

    protected override async Task<int> RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        var zone = Schedule.TimeZone;
        var localNow = TimeZoneInfo.ConvertTime(Context.Time.GetUtcNow(), zone);
        var summaries = Path.Combine(_instance.DataDirectory, "summaries");
        Directory.CreateDirectory(summaries);
        var path = Path.Combine(summaries, "forecast-" + localNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".txt");

        var options = _openMeteo.CurrentValue;
        string body;
        var items = 0;
        if (options.Latitude is not double latitude || options.Longitude is not double longitude)
        {
            body =
                "Open-Meteo daily summary" + Environment.NewLine
                + "Date: " + localNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + Environment.NewLine
                + "Coordinates are unset. Set OpenMeteo:Latitude and OpenMeteo:Longitude." + Environment.NewLine;
            Logger.LogInformation(
                "Forecast summary skipped the network because Open-Meteo coordinates are unset");
        }
        else
        {
            var client = services.GetRequiredService<IOpenMeteoClient>();
            var forecast = await client.GetCurrentTemperatureAsync(latitude, longitude, cancellationToken)
                .ConfigureAwait(false);
            body =
                "Open-Meteo daily summary" + Environment.NewLine
                + "Date: " + localNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + Environment.NewLine
                + "Latitude: " + latitude.ToString(CultureInfo.InvariantCulture) + Environment.NewLine
                + "Longitude: " + longitude.ToString(CultureInfo.InvariantCulture) + Environment.NewLine
                + "TemperatureC: " + forecast.Current!.TemperatureC!.Value.ToString(CultureInfo.InvariantCulture) + Environment.NewLine
                + "ObservedAt: " + (forecast.Current.Time ?? "") + Environment.NewLine;
            items = 1;
            Logger.LogInformation("Wrote forecast summary {Path}", path);
        }

        await File.WriteAllTextAsync(path, body, cancellationToken).ConfigureAwait(false);
        return items;
    }
}
