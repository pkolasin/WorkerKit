using System.Text.Json.Serialization;

namespace Contoso.Billing;

// Validated by the source-generated SampleWorkerOptionsValidator, without reflection.
public sealed class SampleWorkerOptions
{
    public const string SectionName = "Sample";

    /// <summary>When false, <c>run</c> does not call the sample API.</summary>
    public bool Enabled { get; set; }

    [Range(1, 86_400, ErrorMessage = "Sample:PollIntervalSeconds must be between 1 and 86400.")]
    public int PollIntervalSeconds { get; set; } = 300;

    /// <summary>Empty skips the HTTP call. The sample endpoint stays offline until this is set and <see cref="Enabled"/> is true.</summary>
    public string ItemId { get; set; } = "";
}

[OptionsValidator]
public sealed partial class SampleWorkerOptionsValidator : IValidateOptions<SampleWorkerOptions>;

public sealed record SampleItem(string? Id, string? Name);

public interface ISampleApiClient
{
    Task<SampleItem> GetAsync(string id, CancellationToken cancellationToken);
}

public sealed class SampleApiClient(WorkerRestClient restClient) : ISampleApiClient
{
    public Task<SampleItem> GetAsync(string id, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return restClient.GetAsync(
            "items/" + Uri.EscapeDataString(id),
            SampleApiJsonContext.Default.SampleItem,
            cancellationToken);
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(SampleItem))]
internal sealed partial class SampleApiJsonContext : JsonSerializerContext;
