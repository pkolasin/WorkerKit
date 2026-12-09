using System.Text.Json.Serialization;

namespace WorkerKit.Hosting.Cli;

/// <summary>Source-generated metadata for command JSON. Serialization does not reflect.</summary>
[JsonSourceGenerationOptions(
    GenerationMode = JsonSourceGenerationMode.Serialization,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(VersionPayload))]
[JsonSerializable(typeof(CheckConfigReport))]
[JsonSerializable(typeof(string))]
internal partial class CommandJsonContext : JsonSerializerContext
{
}
