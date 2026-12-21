using WorkerKit.Abstractions.Identity;

namespace WorkerKit.Hosting;

/// <summary>Host setup options for <see cref="WorkerHostBuilderExtensions.AddWorkerKit"/>.</summary>
public sealed class WorkerHostOptions
{
    /// <summary>
    /// Install directory used for instance resolution and as the content root when the host is created
    /// through <see cref="WorkerHostBuilder.Create"/>. When null, <see cref="WorkerHostBuilderExtensions.AddWorkerKit"/>
    /// uses the builder content root, then <see cref="AppContext.BaseDirectory"/>.
    /// </summary>
    public string? ContentRoot { get; set; }

    /// <summary>
    /// Host environment name. When null or empty, instance JSON files use the builder environment name.
    /// <see cref="WorkerHostBuilder.Create"/> applies a non-empty value before the builder is created.
    /// </summary>
    public string? EnvironmentName { get; set; }

    /// <summary>
    /// When true, registers the worker telemetry pipeline. The default is false.
    /// </summary>
    public bool EnableTelemetry { get; set; }

    /// <summary>
    /// Application identity. When null, <see cref="AppIdentity.Current"/> is used.
    /// </summary>
    public WorkerAppIdentity? Identity { get; set; }

    /// <summary>
    /// When true, registers Windows Service and systemd integration. The default is true.
    /// </summary>
    public bool OperatingSystemIntegration { get; set; } = true;

    /// <summary>
    /// When true, registers <c>HealthEndpointWorker</c> and its <c>HttpListener</c>.
    /// The default is true. Set false when an ASP.NET Core host maps health on Kestrel.
    /// </summary>
    public bool HttpHealthListener { get; set; } = true;
}
