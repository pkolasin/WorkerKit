using System.Globalization;
using Microsoft.Extensions.Options;
using WorkerKit.Abstractions.Instances;
using WorkerKit.Hosting.Workers;

namespace ExampleHost.Workers;

/// <summary>
/// Deletes files under the instance data directory that are older than the retention window.
/// SQLite database files (<c>*.db</c>, <c>*.db-wal</c>, <c>*.db-shm</c>) are kept so idle queue stores survive cleanup.
/// The cutoff uses <see cref="WorkerContext.Time"/> so tests can freeze the clock.
/// </summary>
public sealed class DataCleanupWorker : ScheduledWorker
{
    public const string WorkerNameValue = "data-cleanup";
    public const string DefaultCron = "0 3 * * 0";
    public const string DefaultTimeZoneId = "Europe/Prague";
    public const int DefaultRetentionDays = 30;

    private readonly IOptionsMonitor<ScheduledWorkerOptions> _scheduleOptions;
    private readonly IInstanceContext _instance;
    private readonly IConfiguration _configuration;

    public DataCleanupWorker(
        WorkerContext context,
        IOptionsMonitor<ScheduledWorkerOptions> scheduleOptions,
        IInstanceContext instance,
        IConfiguration configuration)
        : base(context)
    {
        ArgumentNullException.ThrowIfNull(scheduleOptions);
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(configuration);
        _scheduleOptions = scheduleOptions;
        _instance = instance;
        _configuration = configuration;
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

    protected override Task<int> RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        _ = services;
        var retentionDays = ReadRetentionDays();
        var cutoff = Context.Time.GetUtcNow().UtcDateTime.AddDays(-retentionDays);
        var deleted = 0;
        if (!Directory.Exists(_instance.DataDirectory))
        {
            return Task.FromResult(0);
        }

        foreach (var path in Directory.EnumerateFiles(_instance.DataDirectory, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            DateTime written;
            try
            {
                written = File.GetLastWriteTimeUtc(path);
            }
            catch (IOException)
            {
                continue;
            }

            if (written >= cutoff || IsSqliteDatabaseFile(path))
            {
                continue;
            }

            try
            {
                File.Delete(path);
                deleted++;
            }
            catch (IOException exception)
            {
                Logger.LogWarning(exception, "Could not delete {Path}", path);
            }
        }

        Logger.LogInformation(
            "Data cleanup removed {Count} files older than {Days} days",
            deleted,
            retentionDays);
        return Task.FromResult(deleted);
    }

    private static bool IsSqliteDatabaseFile(string path)
    {
        var name = Path.GetFileName(path);
        return name.EndsWith(".db", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".db-wal", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".db-shm", StringComparison.OrdinalIgnoreCase);
    }

    private int ReadRetentionDays()
    {
        var raw = _configuration[$"{ScheduledWorkerOptions.SectionName}:{WorkerName}:RetentionDays"];
        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var days) && days > 0)
        {
            return days;
        }

        return DefaultRetentionDays;
    }
}
