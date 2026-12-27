using WorkerKit.Abstractions.Workers;
using System.Text.Json.Serialization;
using WorkerKit.Hosting.Health;

namespace WorkerKit.Hosting.Cli;

/// <summary>Source-generated metadata for command JSON. Serialization does not reflect.</summary>
[JsonSourceGenerationOptions(
    GenerationMode = JsonSourceGenerationMode.Serialization,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(VersionPayload))]
[JsonSerializable(typeof(CheckConfigReport))]
[JsonSerializable(typeof(HealthReportFileDocument))]
[JsonSerializable(typeof(WorkerStatusDocument))]
[JsonSerializable(typeof(WorkerControlResult))]
[JsonSerializable(typeof(ModulesPayload))]
[JsonSerializable(typeof(string))]
internal partial class CommandJsonContext : JsonSerializerContext
{
}
