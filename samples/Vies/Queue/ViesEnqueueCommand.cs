using WorkerKit.Abstractions.Commands;
using WorkerKit.Abstractions.Queues;
using WorkerKit.Hosting.Cli;

namespace WorkerKit.Samples.Vies.Queue;

/// <summary>Enqueues one or more VIES VAT ids through <see cref="IWorkQueueWriter{T}"/>.</summary>
public sealed class ViesEnqueueCommand(IWorkQueueWriter<ViesQueuePayload> writer, ICommandOutput output) : IWorkerCommand
{
    public static readonly CommandArgument<string[]> VatIds = new(
        "vat-ids",
        "One or more VAT ids, for example DE123456789. Optional when --file is set.")
    {
        Required = false,
    };

    public static readonly CommandOption<FileInfo> File = new(
        "--file",
        "Path of a text file with one VAT id per line. Blank lines are skipped.");

    public static CommandSpec Spec { get; } = new("enqueue", "Enqueue one VAT id, or a batch of VAT ids, onto the VIES queue.")
    {
        VatIds,
        File,
    };

    public async Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
    {
        List<string> rawIds;
        try
        {
            rawIds = CollectVatIds(args);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException)
        {
            output.WriteError(exception.Message);
            return ExitCodes.Error;
        }

        if (rawIds.Count == 0)
        {
            output.WriteError("Provide at least one VAT id, or --file with one VAT id per line.");
            return ExitCodes.Error;
        }

        var payloads = new List<ViesQueuePayload>(rawIds.Count);
        foreach (var raw in rawIds)
        {
            try
            {
                payloads.Add(ViesQueueEnqueue.PayloadFromVatId(raw));
            }
            catch (ArgumentException exception)
            {
                output.WriteError(exception.Message);
                return ExitCodes.Error;
            }
        }

        if (payloads.Count == 1)
        {
            var payload = payloads[0];
            var id = await writer.EnqueueAsync(
                    payload,
                    ViesQueueEnqueue.OptionsFor(payload, ViesQueueEnqueue.Cli),
                    cancellationToken)
                .ConfigureAwait(false);
            var result = new ViesEnqueueResult(id, payload.CountryCode, payload.VatNumber);
            output.WriteResult(result, ViesJsonContext.Default.ViesEnqueueResult, value => value.Id);
            return ExitCodes.Success;
        }

        var batch = new (ViesQueuePayload Payload, WorkItemEnqueueOptions? Options)[payloads.Count];
        for (var index = 0; index < payloads.Count; index++)
        {
            var payload = payloads[index];
            batch[index] = (payload, ViesQueueEnqueue.OptionsFor(payload, ViesQueueEnqueue.Cli));
        }

        var ids = await writer.EnqueueBatchAsync(batch, cancellationToken).ConfigureAwait(false);
        var items = new ViesEnqueueResult[payloads.Count];
        for (var index = 0; index < payloads.Count; index++)
        {
            items[index] = new ViesEnqueueResult(ids[index], payloads[index].CountryCode, payloads[index].VatNumber);
        }

        var batchResult = new ViesEnqueueBatchResult(items);
        output.WriteResult(
            batchResult,
            ViesJsonContext.Default.ViesEnqueueBatchResult,
            value => string.Join(Environment.NewLine, value.Items.Select(item => item.Id)));
        return ExitCodes.Success;
    }

    private static List<string> CollectVatIds(ICommandArgs args)
    {
        var ids = new List<string>();
        var positional = args.Get(VatIds);
        if (positional is { Length: > 0 })
        {
            foreach (var value in positional)
            {
                if (!string.IsNullOrWhiteSpace(value))
                {
                    ids.Add(value.Trim());
                }
            }
        }

        var file = args.Get(File);
        if (file is not null)
        {
            if (!file.Exists)
            {
                throw new ArgumentException("VAT id file was not found: " + file.FullName);
            }

            foreach (var line in System.IO.File.ReadLines(file.FullName))
            {
                if (!string.IsNullOrWhiteSpace(line))
                {
                    ids.Add(line.Trim());
                }
            }
        }

        return ids;
    }
}
