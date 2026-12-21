using System.Text.Json.Serialization;

namespace WorkerKit.Hosting.Health;

/// <summary>Source-generated metadata for <c>health.json</c>. Serialization does not reflect.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    WriteIndented = true)]
[JsonSerializable(typeof(HealthReportFileDocument))]
internal partial class HealthReportFileJsonContext : JsonSerializerContext
{
}
