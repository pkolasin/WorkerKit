using OpenTelemetry.Exporter;

namespace WorkerKit.Hosting.Telemetry;

/// <summary>Detects an OTLP exporter that another <c>AddOpenTelemetry</c> call already registered.</summary>
internal static class OtlpExporterRegistration
{
    private const string UseOtlpExporterRegistrationTypeName = "OpenTelemetry.Exporter.UseOtlpExporterRegistration";

    /// <summary>
    /// True when <paramref name="services"/> already contains a cross-cutting <c>UseOtlpExporter</c>
    /// registration or a signal-specific OTLP exporter options factory.
    /// </summary>
    /// <param name="services">Service collection to scan.</param>
    /// <returns><see langword="true"/> when an OTLP exporter is already configured.</returns>
    public static bool IsConfigured(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        foreach (var descriptor in services)
        {
            if (IsOtlpType(descriptor.ServiceType)
                || IsOtlpType(descriptor.ImplementationType)
                || IsOtlpType(descriptor.ImplementationInstance?.GetType()))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsOtlpType(Type? type)
    {
        if (type is null)
        {
            return false;
        }

        if (type.FullName == UseOtlpExporterRegistrationTypeName
            || type == typeof(OtlpExporterOptions))
        {
            return true;
        }

        if (!type.IsGenericType)
        {
            return false;
        }

        foreach (var argument in type.GetGenericArguments())
        {
            if (IsOtlpType(argument))
            {
                return true;
            }
        }

        return false;
    }
}
