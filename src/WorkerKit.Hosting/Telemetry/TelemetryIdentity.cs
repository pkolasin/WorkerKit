using WorkerKit.Abstractions.Identity;

using WorkerKit.Abstractions.Instances;
namespace WorkerKit.Hosting.Telemetry;

/// <summary>
/// Resource identity shared by traces, metrics, and the Serilog OTLP sink.
/// <see cref="InstanceName"/> is <c>service.instance.id</c>. The machine name stays in <c>host.name</c>.
/// </summary>
/// <param name="ServiceName">Resource attribute <c>service.name</c>. <see cref="OtelServiceNameKey"/> wins, then <c>service.name</c> from <see cref="OtelResourceAttributesKey"/>, then <see cref="ServiceNameKey"/>, then the application name.</param>
/// <param name="ServiceVersion">Resource attribute <c>service.version</c>.</param>
/// <param name="InstanceName">Resource attribute <c>service.instance.id</c>.</param>
/// <param name="HostName">Resource attribute <c>host.name</c>. <see cref="Create(IConfiguration, string, string, IInstanceContext)"/> sets it from <see cref="Environment.MachineName"/>.</param>
/// <param name="EnvironmentName">Resource attribute <c>deployment.environment.name</c>.</param>
public sealed record TelemetryIdentity(
    string ServiceName,
    string ServiceVersion,
    string InstanceName,
    string HostName,
    string EnvironmentName)
{
    /// <summary>Configuration key <c>Telemetry:ServiceName</c>. A non-white-space value replaces the application name.</summary>
    public const string ServiceNameKey = "Telemetry:ServiceName";

    /// <summary>
    /// Configuration key <c>OTEL_SERVICE_NAME</c>. A non-white-space value is the service name.
    /// The generic host supplies this from the environment variable of the same name.
    /// </summary>
    public const string OtelServiceNameKey = "OTEL_SERVICE_NAME";

    /// <summary>
    /// Configuration key <c>OTEL_RESOURCE_ATTRIBUTES</c>. Comma-separated <c>key=value</c> pairs.
    /// Values are percent-decoded. Pairs that are missing <c>=</c> are ignored.
    /// A non-white-space <c>service.name</c> in this list is the service name when <see cref="OtelServiceNameKey"/> is empty.
    /// <c>service.version</c>, <c>service.instance.id</c>, <c>host.name</c>, <c>deployment.environment.name</c>,
    /// and <c>workerkit.version</c> in this list are ignored.
    /// </summary>
    public const string OtelResourceAttributesKey = "OTEL_RESOURCE_ATTRIBUTES";

    private static readonly string[] ReservedResourceAttributes =
    [
        "service.version",
        "service.instance.id",
        "host.name",
        "deployment.environment.name",
        "workerkit.version",
    ];

    /// <summary>
    /// Extra resource attributes from <see cref="OtelResourceAttributesKey"/> that do not replace WorkerKit attributes.
    /// </summary>
    public IReadOnlyDictionary<string, string> AdditionalResourceAttributes { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Informational version of this library assembly. Resource attribute <c>workerkit.version</c>.</summary>
    public string LibraryVersion { get; init; } = ReadServiceVersion();

    /// <summary>
    /// Builds an identity whose <see cref="ServiceVersion"/> is <see cref="ReadServiceVersion"/>.
    /// <see cref="OtelServiceNameKey"/> is the service name when that value is non-white-space.
    /// Otherwise a non-white-space <c>service.name</c> from <see cref="OtelResourceAttributesKey"/> is used.
    /// Otherwise <see cref="ServiceNameKey"/> replaces <paramref name="applicationName"/> when that value is non-white-space.
    /// </summary>
    /// <param name="configuration">Configuration read for <see cref="ServiceNameKey"/>.</param>
    /// <param name="applicationName">Service name used when <see cref="ServiceNameKey"/> is empty.</param>
    /// <param name="environmentName">Stored as <see cref="EnvironmentName"/>.</param>
    /// <param name="instance">Supplies <see cref="IInstanceContext.InstanceName"/>.</param>
    /// <returns>The resource identity. <see cref="HostName"/> is <see cref="Environment.MachineName"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="configuration"/> or <paramref name="instance"/> is null.</exception>
    public static TelemetryIdentity Create(
        IConfiguration configuration,
        string applicationName,
        string environmentName,
        IInstanceContext instance)
        => Create(configuration, applicationName, ReadServiceVersion(), environmentName, instance);

    /// <summary>
    /// Builds an identity from <paramref name="application"/>.
    /// <see cref="ServiceName"/> is <see cref="WorkerAppIdentity.Name"/> unless <see cref="OtelServiceNameKey"/>,
    /// <c>service.name</c> from <see cref="OtelResourceAttributesKey"/>, or <see cref="ServiceNameKey"/> is set.
    /// That is also the precedence: the environment service name, then the resource-attribute service name, then <see cref="ServiceNameKey"/>.
    /// <see cref="ServiceVersion"/> is <see cref="WorkerAppIdentity.Version"/>.
    /// </summary>
    /// <param name="configuration">Configuration read for <see cref="ServiceNameKey"/>.</param>
    /// <param name="application">Application name and version.</param>
    /// <param name="environmentName">Stored as <see cref="EnvironmentName"/>.</param>
    /// <param name="instance">Supplies <see cref="IInstanceContext.InstanceName"/>.</param>
    /// <returns>The resource identity. <see cref="HostName"/> is <see cref="Environment.MachineName"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="application"/>, <paramref name="configuration"/>, or <paramref name="instance"/> is null.</exception>
    public static TelemetryIdentity Create(
        IConfiguration configuration,
        WorkerAppIdentity application,
        string environmentName,
        IInstanceContext instance)
    {
        ArgumentNullException.ThrowIfNull(application);
        return Create(configuration, application.Name, application.Version, environmentName, instance);
    }

    /// <summary>
    /// Informational version of the WorkerKit.Hosting assembly.
    /// <c>service.version</c> on a host uses <see cref="WorkerAppIdentity.Version"/> instead.
    /// </summary>
    /// <returns>
    /// That informational version with a <c>+</c> suffix removed.
    /// When the attribute is missing, the assembly version, or <c>unknown</c>.
    /// </returns>
    public static string ReadServiceVersion() =>
        WorkerAppIdentity.ReadInformationalVersion(typeof(TelemetryIdentity).Assembly);

    /// <summary>
    /// Copies this identity into Serilog resource attributes:
    /// <c>service.name</c>, <c>service.version</c>, <c>workerkit.version</c>, <c>service.instance.id</c>, <c>host.name</c>, <c>deployment.environment.name</c>,
    /// and <see cref="AdditionalResourceAttributes"/>.
    /// </summary>
    /// <returns>A new dictionary that compares keys ordinally. <c>workerkit.version</c> is <see cref="LibraryVersion"/>. WorkerKit keys are not replaced.</returns>
    public Dictionary<string, object> ToSerilogAttributes()
    {
        var attributes = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["service.name"] = ServiceName,
            ["service.version"] = ServiceVersion,
            ["workerkit.version"] = LibraryVersion,
            ["service.instance.id"] = InstanceName,
            ["host.name"] = HostName,
            ["deployment.environment.name"] = EnvironmentName,
        };
        foreach (var (key, value) in AdditionalResourceAttributes)
        {
            attributes.TryAdd(key, value);
        }

        return attributes;
    }

    private static TelemetryIdentity Create(
        IConfiguration configuration,
        string applicationName,
        string serviceVersion,
        string environmentName,
        IInstanceContext instance)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(instance);
        var parsed = ParseResourceAttributes(configuration[OtelResourceAttributesKey]);
        var serviceName = FirstNonWhiteSpace(
            configuration[OtelServiceNameKey],
            parsed.ServiceName,
            configuration[ServiceNameKey],
            applicationName);
        return new TelemetryIdentity(
            serviceName,
            serviceVersion,
            instance.InstanceName,
            Environment.MachineName,
            environmentName)
        {
            AdditionalResourceAttributes = parsed.Attributes,
        };
    }

    private static string FirstNonWhiteSpace(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        return "";
    }

    private readonly record struct ParsedResourceAttributes(Dictionary<string, string> Attributes, string? ServiceName);

    private static ParsedResourceAttributes ParseResourceAttributes(string? text)
    {
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
        string? serviceName = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return new ParsedResourceAttributes(attributes, null);
        }

        foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var split = part.IndexOf('=');
            if (split <= 0)
            {
                continue;
            }

            var key = part[..split].Trim();
            if (key.Length == 0)
            {
                continue;
            }

            var value = Uri.UnescapeDataString(part[(split + 1)..].Trim());
            if (string.Equals(key, "service.name", StringComparison.Ordinal))
            {
                serviceName = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
                continue;
            }

            if (IsReserved(key))
            {
                continue;
            }

            attributes[key] = value;
        }

        return new ParsedResourceAttributes(attributes, serviceName);
    }

    private static bool IsReserved(string key)
    {
        foreach (var reserved in ReservedResourceAttributes)
        {
            if (string.Equals(key, reserved, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
