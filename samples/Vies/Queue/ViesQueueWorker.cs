using WorkerKit.Abstractions.Options;
using WorkerKit.Abstractions.Queues;
using WorkerKit.Hosting.Workers;

namespace WorkerKit.Samples.Vies.Queue;

/// <summary>
/// Queue of VIES lookups. <c>Queue:vies-queue:Enabled</c> defaults to false,
/// so <c>run</c> does not poll this queue until it is turned on.
/// Storage is selected by <c>Queue:vies-queue:Storage</c>.
/// </summary>
public sealed class ViesQueueWorker : QueueWorker<ViesQueuePayload>
{
    public const string WorkerNameValue = "vies-queue";

    private readonly IWorkQueueWriter<ViesQueuePayload> _writer;
    private readonly IOptionsMonitor<ViesQueueOptions> _vies;

    public ViesQueueWorker(
        WorkerContext context,
        IWorkQueue<ViesQueuePayload> queue,
        IWorkQueueWriter<ViesQueuePayload> writer,
        IOptionsMonitor<QueueWorkerOptions> options,
        IOptionsMonitor<ViesQueueOptions> vies)
        : base(context, queue, options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(vies);
        _writer = writer;
        _vies = vies;
    }

    protected override string WorkerName => WorkerNameValue;

    protected override void LogDisabled()
    {
        Logger.LogInformation("VIES queue worker is disabled (Queue:vies-queue:Enabled = false)");
    }

    protected override async Task OnStartingAsync(CancellationToken cancellationToken)
    {
        var options = _vies.CurrentValue;
        if (string.IsNullOrWhiteSpace(options.CountryCode) || string.IsNullOrWhiteSpace(options.VatNumber))
        {
            Logger.LogInformation(
                "VIES queue worker started. Set Queue:vies-queue:CountryCode and VatNumber to enqueue one lookup");
            return;
        }

        var payload = ViesQueueEnqueue.Payload(options.CountryCode, options.VatNumber);
        await _writer.EnqueueAsync(
                payload,
                ViesQueueEnqueue.OptionsFor(payload, ViesQueueEnqueue.Startup),
                cancellationToken)
            .ConfigureAwait(false);
        Logger.LogInformation("Enqueued VIES lookup {Country}{VatNumber}", payload.CountryCode, payload.VatNumber);
    }
}
