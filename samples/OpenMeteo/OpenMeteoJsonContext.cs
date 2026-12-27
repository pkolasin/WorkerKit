using System.Text.Json.Serialization;

namespace WorkerKit.Samples.OpenMeteo;

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(OpenMeteoForecast))]
internal sealed partial class OpenMeteoJsonContext : JsonSerializerContext;
