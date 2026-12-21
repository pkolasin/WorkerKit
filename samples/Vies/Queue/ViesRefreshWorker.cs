using WorkerKit.Abstractions.Queues;
using WorkerKit.Hosting.Workers;

namespace WorkerKit.Samples.Vies.Queue;

/// <summary>
/// Weekday producer that enqueues configured VAT ids onto <see cref="IWorkQueueWriter{T}"/>.
/// Default cron is <c>0 6 * * 1-5</c>. <c>RunOnStartup</c> defaults to false.
/// </summary>
public sealed class ViesRefreshWorker : ScheduledWorker
{
    public const string WorkerNameValue = "vies-refresh";
    public const string DefaultCron = "0 6 * * 1-5";
    public const string DefaultTimeZoneId = "UTC";

    private readonly IWorkQueueWriter<ViesQueuePayload> _writer;
    private readonly IOptionsMonitor<ScheduledWorkerOptions> _scheduleOptions;
    private readonly IOptionsMonitor<ViesQueueOptions> _vies;

    public ViesRefreshWorker(
        WorkerContext context,
        IWorkQueueWriter<ViesQueuePayload> writer,
        IOptionsMonitor<ScheduledWorkerOptions> scheduleOptions,
        IOptionsMonitor<ViesQueueOptions> vies)
        : base(context)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(scheduleOptions);
        ArgumentNullException.ThrowIfNull(vies);
        _writer = writer;
        _scheduleOptions = scheduleOptions;
        _vies = vies;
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
        _ = services;
        var vatIds = ViesQueueEnqueue.ConfiguredVatIds(_vies.CurrentValue);
        if (vatIds.Count == 0)
        {
            Logger.LogInformation(
                "VIES refresh skipped. Set Queue:vies-queue:VatIds, or CountryCode and VatNumber, to enqueue lookups");
            return 0;
        }

        var batch = new List<(ViesQueuePayload Payload, WorkItemEnqueueOptions? Options)>(vatIds.Count);
        foreach (var vatId in vatIds)
        {
            ViesQueuePayload payload;
            try
            {
                payload = ViesQueueEnqueue.PayloadFromVatId(vatId);
            }
            catch (ArgumentException exception)
            {
                Logger.LogWarning(exception, "Skipping invalid VIES VAT id {VatId}", vatId);
                continue;
            }

            batch.Add((payload, ViesQueueEnqueue.OptionsFor(payload, ViesQueueEnqueue.Schedule)));
        }

        if (batch.Count == 0)
        {
            return 0;
        }

        if (batch.Count == 1)
        {
            await _writer.EnqueueAsync(batch[0].Payload, batch[0].Options, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await _writer.EnqueueBatchAsync(batch, cancellationToken).ConfigureAwait(false);
        }

        Logger.LogInformation("Enqueued {Count} VIES lookups from the weekday refresh", batch.Count);
        return batch.Count;
    }
}
