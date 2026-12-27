using System.Text.Json.Serialization;
using WorkerKit.Abstractions.Workers;

namespace WorkerKit.Hosting.Health;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(WorkerStatusDocument))]
[JsonSerializable(typeof(WorkerStatusSummaryDocument))]
internal partial class WorkerStatusJsonContext : JsonSerializerContext
{
}

internal sealed class WorkerStatusSummaryDocument
{
    public string Status { get; set; } = "";
    public string Timestamp { get; set; } = "";
    public string Instance { get; set; } = "";
    public string Version { get; set; } = "";
}
