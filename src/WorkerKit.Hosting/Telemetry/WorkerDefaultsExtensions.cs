using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using WorkerKit.Abstractions.Identity;
using WorkerKit.Hosting.Health;
using WorkerKit.Hosting.Logging;

using WorkerKit.Abstractions.Instances;
using WorkerKit.Abstractions.Workers;
namespace WorkerKit.Hosting.Telemetry;

/// <summary>Registers WorkerKit traces, metrics, and the iteration observer on a host builder.</summary>
public static class WorkerDefaultsExtensions
{
    /// <summary>
    /// Registers traces, metrics, and the iteration observer for <c>run</c> and for a connector command
    /// that opts in. The OTLP exporter is added only when <c>OTEL_EXPORTER_OTLP_ENDPOINT</c> is set.
    /// </summary>
    /// <param name="builder">Host builder that receives the OpenTelemetry registrations.</param>
    /// <param name="instance">Instance id written to <c>service.instance.id</c>.</param>
    /// <param name="application">
    /// When set, <see cref="WorkerAppIdentity.Name"/> and <see cref="WorkerAppIdentity.Version"/> identify the service.
    /// When null, the host application name is the service name and <see cref="TelemetryIdentity.ReadServiceVersion"/> is the service version.
    /// </param>
    /// <returns><paramref name="builder"/>, so calls can be chained.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> or <paramref name="instance"/> is null.</exception>
    /// <remarks>
    /// Replaces <see cref="IWorkerIterationObserver"/> with <see cref="TelemetryWorkerIterationObserver"/>.
    /// The OTLP exporter is attached to traces, metrics, and logs when <c>OTEL_EXPORTER_OTLP_ENDPOINT</c> is set
    /// and no OTLP exporter is already registered on the service collection.
    /// Activity source and meter names from <see cref="TelemetrySourceRegistry"/> are read when the
    /// tracer and meter providers are built, so a name registered after this call is still subscribed.
    /// </remarks>
    public static IHostApplicationBuilder AddWorkerDefaults(
        this IHostApplicationBuilder builder,
        IInstanceContext instance,
        WorkerAppIdentity? application = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(instance);

        var identity = application is null
            ? TelemetryIdentity.Create(
                builder.Configuration,
                builder.Environment.ApplicationName,
                builder.Environment.EnvironmentName,
                instance)
            : TelemetryIdentity.Create(
                builder.Configuration,
                application,
                builder.Environment.EnvironmentName,
                instance);
        var export = OtlpLogExportSettings.IsEnabled(builder.Configuration);
        var otlpAlreadyConfigured = OtlpExporterRegistration.IsConfigured(builder.Services);
        var addOtlpExporter = export && !otlpAlreadyConfigured;
        builder.Services.AddSingleton(identity);
        builder.Services.AddSingleton(new TelemetryPipeline(export));
        builder.Services.AddSingleton<WorkerTelemetry>();
        builder.Services.Replace(ServiceDescriptor.Singleton<IWorkerIterationObserver, TelemetryWorkerIterationObserver>());
        builder.Services.AddSingleton<IHealthCheckPublisher, MetricsHealthCheckPublisher>();

        var otel = builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource
                .AddService(
                    identity.ServiceName,
                    serviceVersion: identity.ServiceVersion,
                    serviceInstanceId: identity.InstanceName,
                    autoGenerateServiceInstanceId: false)
                .AddAttributes(
                [
                    new KeyValuePair<string, object>("host.name", identity.HostName),
                    new KeyValuePair<string, object>("deployment.environment.name", identity.EnvironmentName),
                    new KeyValuePair<string, object>("workerkit.version", identity.LibraryVersion),
                ])
                .AddAttributes(identity.AdditionalResourceAttributes.Select(
                    pair => new KeyValuePair<string, object>(pair.Key, pair.Value))))
            .WithTracing(tracing =>
            {
                tracing.AddSource(WorkerTelemetry.SourceName);
                tracing.AddHttpClientInstrumentation();
                if (addOtlpExporter)
                {
                    tracing.AddOtlpExporter();
                }
            })
            .WithMetrics(metrics =>
            {
                metrics.AddMeter(WorkerTelemetry.MeterName);
                metrics
                    .AddHttpClientInstrumentation()
                    .AddRuntimeInstrumentation();
                if (addOtlpExporter)
                {
                    metrics.AddOtlpExporter();
                }
            });

        // WithTracing and ConfigureOpenTelemetryTracerProvider(Action<TracerProviderBuilder>)
        // run when they are registered. The IServiceProvider overload runs when the provider
        // is built, so names added after AddWorkerDefaults are still subscribed.
        builder.Services.ConfigureOpenTelemetryTracerProvider(static (serviceProvider, tracing) =>
        {
            var registry = serviceProvider.GetService<TelemetrySourceRegistry>();
            if (registry is null)
            {
                return;
            }

            foreach (var name in registry.ActivitySourceNames)
            {
                tracing.AddSource(name);
            }
        });
        builder.Services.ConfigureOpenTelemetryMeterProvider(static (serviceProvider, metrics) =>
        {
            var registry = serviceProvider.GetService<TelemetrySourceRegistry>();
            if (registry is null)
            {
                return;
            }

            foreach (var name in registry.MeterNames)
            {
                metrics.AddMeter(name);
            }
        });

        var logSettings = OtlpLogExportSettings.FromConfiguration(builder.Configuration);
        if (logSettings is not null)
        {
            // UseOtlpExporter already attached a log exporter. A second signal-specific
            // AddOtlpExporter on the same collection throws, so skip it when one is present.
            otel.WithLogging(
                addOtlpExporter
                    ? logging => logging.AddOtlpExporter(options => OtlpLogExporterConfiguration.Apply(options, logSettings))
                    : null,
                options =>
                {
                    options.IncludeFormattedMessage = true;
                    options.IncludeScopes = true;
                });
            builder.Services.AddSingleton<ILogFlusher, OpenTelemetryLogFlusher>();
        }

        return builder;
    }
}
