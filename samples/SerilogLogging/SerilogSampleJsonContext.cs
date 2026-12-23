using System.Text.Json.Serialization;

namespace WorkerKit.Samples.SerilogLogging;

public sealed record LogDemoResult(
    int CustomSinkCapturedCount,
    bool LogFileEnabled,
    string LogFileWriter,
    bool SeqEnabled,
    string? LastCapturedMessage,
    string? InstanceName);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(LogDemoResult))]
internal sealed partial class SerilogSampleJsonContext : JsonSerializerContext;
