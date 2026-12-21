using WorkerKit.Abstractions.Queues;

namespace WorkerKit.Samples.Vies.Queue;

/// <summary>Builds VIES queue payloads and enqueue options with a dedup key and a <c>source</c> header.</summary>
internal static class ViesQueueEnqueue
{
    public const string SourceHeader = "source";

    public const string Startup = "startup";

    public const string Cli = "cli";

    public const string Schedule = "schedule";

    public static ViesQueuePayload Payload(string countryCode, string vatNumber)
    {
        var country = ViesVatNumber.NormalizeCountry(countryCode);
        var number = ViesVatNumber.NormalizeNumber(country, vatNumber);
        return new ViesQueuePayload(country, number);
    }

    public static ViesQueuePayload PayloadFromVatId(string vatId)
    {
        var (country, number) = ViesVatNumber.Parse(vatId);
        return new ViesQueuePayload(country, number);
    }

    public static WorkItemEnqueueOptions OptionsFor(ViesQueuePayload payload, string source)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        return new WorkItemEnqueueOptions(
            DeduplicationKey: payload.CountryCode + payload.VatNumber,
            Headers: new Dictionary<string, string>(StringComparer.Ordinal) { [SourceHeader] = source });
    }

    public static IReadOnlyList<string> ConfiguredVatIds(ViesQueueOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var ids = new List<string>();
        if (options.VatIds is { Length: > 0 })
        {
            foreach (var id in options.VatIds)
            {
                if (!string.IsNullOrWhiteSpace(id))
                {
                    ids.Add(id.Trim());
                }
            }
        }

        if (ids.Count == 0
            && !string.IsNullOrWhiteSpace(options.CountryCode)
            && !string.IsNullOrWhiteSpace(options.VatNumber))
        {
            ids.Add(options.CountryCode.Trim() + options.VatNumber.Trim());
        }

        return ids;
    }
}
