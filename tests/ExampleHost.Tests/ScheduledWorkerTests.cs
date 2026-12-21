using ExampleHost.Composition;
using ExampleHost.Workers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WorkerKit.Abstractions.Instances;
using WorkerKit.Hosting;
using WorkerKit.Hosting.Workers;
using WorkerKit.Samples.OpenMeteo;
using WorkerKit.Testing;

namespace ExampleHost.Tests;

public sealed class ScheduledWorkerTests
{
    [Fact]
    public async Task Forecast_summary_writes_a_daily_file_without_the_network_when_coordinates_are_unset()
    {
        await using var tester = CreateTester();
        tester.Time.SetUtcNow(new DateTimeOffset(2026, 12, 21, 6, 0, 0, TimeSpan.Zero));

        var result = await tester.RunIterationAsync<DailyForecastSummaryWorker>();

        Assert.Equal(WorkerIterationStatus.Succeeded, result.Status);
        Assert.Equal(0, result.ItemCount);
        var path = SummaryPath(tester, "20261221");
        Assert.True(File.Exists(path));
        var text = await File.ReadAllTextAsync(path);
        Assert.Contains("Coordinates are unset", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Forecast_summary_writes_the_open_meteo_temperature()
    {
        var client = new StubForecastClient(12.5, "2026-12-21T07:00");
        await using var tester = CreateTester(client, latitude: "50.08", longitude: "14.44");
        tester.Time.SetUtcNow(new DateTimeOffset(2026, 12, 21, 6, 0, 0, TimeSpan.Zero));

        var result = await tester.RunIterationAsync<DailyForecastSummaryWorker>();

        Assert.Equal(WorkerIterationStatus.Succeeded, result.Status);
        Assert.Equal(1, result.ItemCount);
        Assert.Equal(1, client.Calls);
        var text = await File.ReadAllTextAsync(SummaryPath(tester, "20261221"));
        Assert.Contains("TemperatureC: 12.5", text, StringComparison.Ordinal);
        Assert.Contains("Latitude: 50.08", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Data_cleanup_deletes_files_older_than_the_retention_window()
    {
        await using var tester = CreateTester();
        var now = new DateTimeOffset(2026, 12, 21, 3, 0, 0, TimeSpan.Zero);
        tester.Time.SetUtcNow(now);
        var data = tester.Services.GetRequiredService<IInstanceContext>().DataDirectory;
        var summaries = Path.Combine(data, "summaries");
        Directory.CreateDirectory(summaries);
        var stale = Path.Combine(summaries, "forecast-20261101.txt");
        var fresh = Path.Combine(summaries, "forecast-20261220.txt");
        await File.WriteAllTextAsync(stale, "old");
        await File.WriteAllTextAsync(fresh, "new");
        File.SetLastWriteTimeUtc(stale, now.UtcDateTime.AddDays(-40));
        File.SetLastWriteTimeUtc(fresh, now.UtcDateTime.AddDays(-2));

        var result = await tester.RunIterationAsync<DataCleanupWorker>();

        Assert.Equal(WorkerIterationStatus.Succeeded, result.Status);
        Assert.Equal(1, result.ItemCount);
        Assert.False(File.Exists(stale));
        Assert.True(File.Exists(fresh));
    }

    [Fact]
    public async Task Data_cleanup_keeps_sqlite_queue_files_and_deletes_other_old_files()
    {
        await using var tester = CreateTester();
        var now = new DateTimeOffset(2026, 12, 21, 3, 0, 0, TimeSpan.Zero);
        tester.Time.SetUtcNow(now);
        var data = tester.Services.GetRequiredService<IInstanceContext>().DataDirectory;
        Directory.CreateDirectory(data);
        var staleText = Path.Combine(data, "notes.txt");
        var db = Path.Combine(data, "vies-queue.db");
        var wal = Path.Combine(data, "vies-queue.db-wal");
        var shm = Path.Combine(data, "OUTBOUND-QUEUE.DB-SHM");
        await File.WriteAllTextAsync(staleText, "old");
        await File.WriteAllTextAsync(db, "db");
        await File.WriteAllTextAsync(wal, "wal");
        await File.WriteAllTextAsync(shm, "shm");
        var old = now.UtcDateTime.AddDays(-40);
        File.SetLastWriteTimeUtc(staleText, old);
        File.SetLastWriteTimeUtc(db, old);
        File.SetLastWriteTimeUtc(wal, old);
        File.SetLastWriteTimeUtc(shm, old);

        var result = await tester.RunIterationAsync<DataCleanupWorker>();

        Assert.Equal(WorkerIterationStatus.Succeeded, result.Status);
        Assert.Equal(1, result.ItemCount);
        Assert.False(File.Exists(staleText));
        Assert.True(File.Exists(db));
        Assert.True(File.Exists(wal));
        Assert.True(File.Exists(shm));
    }

    [Fact]
    public async Task Check_config_accepts_the_shipped_scheduled_sections()
    {
        await using var tester = WorkerAppTester.Create<Program>()
            .ConfigureApp(app => app.AddExampleConnector())
            .UseSetting("Scheduled:forecast-summary:Cron", DailyForecastSummaryWorker.DefaultCron)
            .UseSetting("Scheduled:forecast-summary:TimeZone", DailyForecastSummaryWorker.DefaultTimeZoneId)
            .UseSetting("Scheduled:forecast-summary:Enabled", "true")
            .UseSetting("Scheduled:forecast-summary:RunOnStartup", "false")
            .UseSetting("Scheduled:data-cleanup:Cron", DataCleanupWorker.DefaultCron)
            .UseSetting("Scheduled:data-cleanup:TimeZone", DataCleanupWorker.DefaultTimeZoneId)
            .UseSetting("Scheduled:data-cleanup:Enabled", "true")
            .UseSetting("Scheduled:data-cleanup:RunOnStartup", "false")
            .UseSetting("Scheduled:vies-refresh:Cron", "0 6 * * 1-5")
            .UseSetting("Scheduled:vies-refresh:TimeZone", "UTC")
            .UseSetting("Scheduled:vies-refresh:Enabled", "true")
            .UseSetting("Scheduled:vies-refresh:RunOnStartup", "false")
            .Build();

        var capture = await tester.RunCommandAsync("check-config");

        Assert.Equal(0, capture.ExitCode);
        Assert.Contains("Scheduled:forecast-summary:Cron", capture.StandardOutput, StringComparison.Ordinal);
        Assert.Contains("Scheduled:data-cleanup:Cron", capture.StandardOutput, StringComparison.Ordinal);
        Assert.Contains("Scheduled:vies-refresh:Cron", capture.StandardOutput, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Check_config_rejects_an_invalid_forecast_summary_cron()
    {
        await using var tester = WorkerAppTester.Create<Program>()
            .ConfigureApp(app => app.AddExampleConnector())
            .UseSetting("Scheduled:forecast-summary:Cron", "not a cron")
            .UseSetting("Scheduled:data-cleanup:Cron", DataCleanupWorker.DefaultCron)
            .Build();

        var capture = await tester.RunCommandAsync("check-config");

        Assert.Equal(1, capture.ExitCode);
        Assert.Contains("Scheduled:forecast-summary:Cron", capture.StandardError, StringComparison.Ordinal);
    }

    [Fact]
    public void Shipped_appsettings_keep_scheduled_workers_off_startup()
    {
        using var host = ExampleHosts.Create(
            [],
            contentRoot: RepoPaths.HostProject(),
            environmentName: "Production").Build();

        var forecast = host.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<ScheduledWorkerOptions>>()
            .Get(DailyForecastSummaryWorker.WorkerNameValue);
        var cleanup = host.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<ScheduledWorkerOptions>>()
            .Get(DataCleanupWorker.WorkerNameValue);
        var refresh = host.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<ScheduledWorkerOptions>>()
            .Get(WorkerKit.Samples.Vies.Queue.ViesRefreshWorker.WorkerNameValue);

        Assert.Equal("0 7 * * *", forecast.Cron);
        Assert.Equal("Europe/Prague", forecast.TimeZone);
        Assert.True(forecast.Enabled);
        Assert.False(forecast.RunOnStartup);
        Assert.Equal("0 3 * * 0", cleanup.Cron);
        Assert.Equal("Europe/Prague", cleanup.TimeZone);
        Assert.True(cleanup.Enabled);
        Assert.False(cleanup.RunOnStartup);
        Assert.Equal("0 6 * * 1-5", refresh.Cron);
        Assert.Equal("UTC", refresh.TimeZone);
        Assert.True(refresh.Enabled);
        Assert.False(refresh.RunOnStartup);
        Assert.Empty(StartupValidation.GetFailures(host.Services));
    }

    private static WorkerAppTester CreateTester(
        IOpenMeteoClient? client = null,
        string? latitude = null,
        string? longitude = null)
    {
        var builder = WorkerAppTester.Create<Program>()
            .ConfigureApp(app => app.AddExampleConnector())
            .UseSetting("Scheduled:forecast-summary:Cron", DailyForecastSummaryWorker.DefaultCron)
            .UseSetting("Scheduled:forecast-summary:TimeZone", DailyForecastSummaryWorker.DefaultTimeZoneId)
            .UseSetting("Scheduled:forecast-summary:RunOnStartup", "false")
            .UseSetting("Scheduled:data-cleanup:Cron", DataCleanupWorker.DefaultCron)
            .UseSetting("Scheduled:data-cleanup:TimeZone", DataCleanupWorker.DefaultTimeZoneId)
            .UseSetting("Scheduled:data-cleanup:RunOnStartup", "false")
            .UseSetting("Scheduled:data-cleanup:RetentionDays", "30")
            .UseSetting("Scheduled:vies-refresh:Cron", "0 6 * * 1-5")
            .UseSetting("Scheduled:vies-refresh:TimeZone", "UTC")
            .UseSetting("Scheduled:vies-refresh:RunOnStartup", "false");
        if (latitude is not null)
        {
            builder.UseSetting("OpenMeteo:Latitude", latitude);
        }

        if (longitude is not null)
        {
            builder.UseSetting("OpenMeteo:Longitude", longitude);
        }

        if (client is not null)
        {
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IOpenMeteoClient>();
                services.AddSingleton(client);
            });
        }

        return builder.Build();
    }

    private static string SummaryPath(WorkerAppTester tester, string date) =>
        Path.Combine(
            tester.Services.GetRequiredService<IInstanceContext>().DataDirectory,
            "summaries",
            "forecast-" + date + ".txt");

    private sealed class StubForecastClient(double temperatureC, string time) : IOpenMeteoClient
    {
        public int Calls { get; private set; }

        public Task<OpenMeteoForecast> GetCurrentTemperatureAsync(
            double latitude,
            double longitude,
            CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new OpenMeteoForecast
            {
                Current = new OpenMeteoCurrent
                {
                    TemperatureC = temperatureC,
                    Time = time,
                },
            });
        }
    }
}
