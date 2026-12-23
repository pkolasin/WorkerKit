using System.Text.Json.Serialization;
using WorkerKit.Samples.AspNetCoreHost.Modules.Catalog;

namespace WorkerKit.Samples.AspNetCoreHost;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    GenerationMode = JsonSourceGenerationMode.Serialization)]
[JsonSerializable(typeof(RoutesResult))]
internal sealed partial class AspNetCoreHostJsonContext : JsonSerializerContext;
