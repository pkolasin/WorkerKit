using System.Text;
using OpenTelemetry.Exporter;

namespace WorkerKit.Hosting.Telemetry;

/// <summary>Copies <see cref="OtlpLogExportSettings"/> onto the OpenTelemetry log exporter.</summary>
internal static class OtlpLogExporterConfiguration
{
    public static void Apply(OtlpExporterOptions options, OtlpLogExportSettings settings)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(settings);
        var endpoint = settings.LogsEndpoint ?? settings.Endpoint;
        if (settings.LogsEndpoint is null
            && settings.Protocol == OtlpProtocolKind.HttpProtobuf
            && Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
            && (uri.AbsolutePath is "" or "/"))
        {
            endpoint = endpoint.TrimEnd('/') + "/v1/logs";
        }

        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var target))
        {
            throw new InvalidOperationException($"OTEL_EXPORTER_OTLP_ENDPOINT '{endpoint}' is not an absolute URI.");
        }

        options.Endpoint = target;
        options.Protocol = settings.Protocol == OtlpProtocolKind.HttpProtobuf
            ? OtlpExportProtocol.HttpProtobuf
            : OtlpExportProtocol.Grpc;
        if (settings.Headers.Count > 0)
        {
            var builder = new StringBuilder();
            foreach (var (key, value) in settings.Headers)
            {
                if (builder.Length > 0)
                {
                    builder.Append(',');
                }

                builder.Append(Uri.EscapeDataString(key));
                builder.Append('=');
                builder.Append(Uri.EscapeDataString(value));
            }

            options.Headers = builder.ToString();
        }
    }
}
