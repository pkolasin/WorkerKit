using System.Text.Json.Serialization;
using WorkerKit.Samples.ModularHost.Modules.Audit;
using WorkerKit.Samples.ModularHost.Modules.Ingest;

namespace WorkerKit.Samples.ModularHost;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    GenerationMode = JsonSourceGenerationMode.Serialization)]
[JsonSerializable(typeof(IngestStatusResult))]
[JsonSerializable(typeof(IngestReplayResult))]
[JsonSerializable(typeof(AuditSummaryResult))]
[JsonSerializable(typeof(AuditPurgeResult))]
internal sealed partial class ModularHostJsonContext : JsonSerializerContext;
