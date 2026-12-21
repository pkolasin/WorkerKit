using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using WorkerKit.Hosting.Telemetry;

namespace WorkerKit.Hosting.Tests;

/// <summary>
/// Aspire sets <c>OTEL_EXPORTER_OTLP_ENDPOINT</c>, <c>OTEL_EXPORTER_OTLP_PROTOCOL</c>, and
/// <c>OTEL_SERVICE_NAME</c> on each resource. These tests export to an in-process HTTP listener.
/// </summary>
public sealed class AspireOtlpExportTests
{
    private const string ServiceName = "workerkit-aspire-otlp";
    private const string CustomSourceName = "tests.aspire.custom";
    private const string CustomMeterName = "tests.aspire.custom";
    private const string SpanName = "aspire-otlp-span";
    private const string LogMarker = "aspire-otlp-log-marker";
    private const string MetricName = "aspire.otlp.marker";
    private const string BuiltinSpanName = "aspire-otlp-builtin-span";

    [Fact]
    public async Task Http_protobuf_environment_exports_logs_traces_and_metrics()
    {
        await OtelEnvironmentGate.Lock.WaitAsync();
        await using var collector = OtlpHttpCollector.Start();
        var previous = CaptureOtelEnvironment();
        var contentRoot = Directory.CreateTempSubdirectory("wk-otlp-");
        try
        {
            ApplyAspireEnvironment(collector.Endpoint);
            using var host = CreateTelemetryHost(contentRoot.FullName, configure: builder =>
            {
                builder.AddActivitySource(CustomSourceName);
                builder.AddMeter(CustomMeterName);
            }).Build();

            await host.StartAsync();
            try
            {
                EmitSignals(host.Services, includeBuiltin: false);
                AssertFlushed(host.Services);
                AssertExportedOnce(collector, includeBuiltin: false);
            }
            finally
            {
                await host.StopAsync();
            }

            AssertExportedOnce(collector, includeBuiltin: false);
        }
        finally
        {
            RestoreOtelEnvironment(previous);
            OtelEnvironmentGate.Lock.Release();
            TryDelete(contentRoot);
        }
    }

    [Fact]
    public async Task UseOtlpExporter_coexists_with_AddWorkerDefaults_and_exports_once()
    {
        await OtelEnvironmentGate.Lock.WaitAsync();
        await using var collector = OtlpHttpCollector.Start();
        var previous = CaptureOtelEnvironment();
        var contentRoot = Directory.CreateTempSubdirectory("wk-otlp-coexist-");
        try
        {
            ApplyAspireEnvironment(collector.Endpoint);
            var builder = CreateTelemetryHost(contentRoot.FullName, configure: app =>
            {
                // Same shape as Aspire AddServiceDefaults: OpenTelemetry, then UseOtlpExporter,
                // before WorkerKit registers its pipeline.
                app.Logging.AddOpenTelemetry(logging =>
                {
                    logging.IncludeFormattedMessage = true;
                    logging.IncludeScopes = true;
                });
                app.Services.AddOpenTelemetry()
                    .WithTracing(tracing => tracing.AddHttpClientInstrumentation())
                    .WithMetrics(metrics => metrics.AddRuntimeInstrumentation())
                    .UseOtlpExporter();
                app.AddActivitySource(CustomSourceName);
                app.AddMeter(CustomMeterName);
            });
            using var host = builder.Build();

            await host.StartAsync();
            try
            {
                EmitSignals(host.Services, includeBuiltin: true);
                AssertFlushed(host.Services);
                AssertExportedOnce(collector, includeBuiltin: true);
                Assert.True(host.Services.GetRequiredService<TelemetryPipeline>().OtlpExporterEnabled);
                Assert.True(OtlpExporterRegistration.IsConfigured(builder.Services));
            }
            finally
            {
                await host.StopAsync();
            }

            AssertExportedOnce(collector, includeBuiltin: true);
        }
        finally
        {
            RestoreOtelEnvironment(previous);
            OtelEnvironmentGate.Lock.Release();
            TryDelete(contentRoot);
        }
    }

    private static HostApplicationBuilder CreateTelemetryHost(string contentRoot, Action<HostApplicationBuilder> configure) =>
        WorkerHostBuilder.Create(
            [],
            contentRoot: contentRoot,
            environmentName: "Production",
            configure: configure,
            enableTelemetry: true,
            operatingSystemIntegration: false);

    private static void EmitSignals(IServiceProvider services, bool includeBuiltin)
    {
        _ = services.GetRequiredService<TracerProvider>();
        _ = services.GetRequiredService<MeterProvider>();
        _ = services.GetRequiredService<LoggerProvider>();

        services.GetRequiredService<ILoggerFactory>().CreateLogger("AspireOtlpProbe").LogInformation(LogMarker);

        using (var source = new ActivitySource(CustomSourceName))
        using (var activity = source.StartActivity(SpanName))
        {
            Assert.NotNull(activity);
        }

        using (var meter = new Meter(CustomMeterName))
        {
            meter.CreateCounter<long>(MetricName).Add(1);
        }

        if (!includeBuiltin)
        {
            return;
        }

        using (var source = new ActivitySource(WorkerTelemetry.SourceName))
        using (var activity = source.StartActivity(BuiltinSpanName))
        {
            Assert.NotNull(activity);
        }

        services.GetRequiredService<WorkerTelemetry>().RecordIteration("aspire-probe", "success", TimeSpan.FromMilliseconds(1), 0);
    }

    private static void AssertFlushed(IServiceProvider services)
    {
        Assert.True(services.GetRequiredService<TracerProvider>().ForceFlush(TelemetryShutdown.FlushTimeoutMilliseconds));
        Assert.True(services.GetRequiredService<MeterProvider>().ForceFlush(TelemetryShutdown.FlushTimeoutMilliseconds));
        Assert.True(services.GetRequiredService<LoggerProvider>().ForceFlush(TelemetryShutdown.FlushTimeoutMilliseconds));
    }

    private static void AssertExportedOnce(OtlpHttpCollector collector, bool includeBuiltin)
    {
        AssertMarkerOnce(collector, "/v1/logs", LogMarker);
        AssertMarkerOnce(collector, "/v1/traces", SpanName);
        AssertMarkerOnce(collector, "/v1/metrics", MetricName);
        Assert.True(collector.Contains("/v1/traces", ServiceName), collector.Describe());
        Assert.True(collector.Contains("/v1/logs", ServiceName), collector.Describe());
        Assert.True(collector.Contains("/v1/metrics", ServiceName), collector.Describe());
        Assert.True(collector.Count("/v1/traces") == 1, collector.Describe());
        Assert.True(collector.Count("/v1/logs") == 1, collector.Describe());
        Assert.True(collector.Count("/v1/metrics") == 1, collector.Describe());
        if (!includeBuiltin)
        {
            return;
        }

        AssertMarkerOnce(collector, "/v1/traces", BuiltinSpanName);
        Assert.True(collector.Contains("/v1/metrics", "worker.iterations"), collector.Describe());
    }

    private static void AssertMarkerOnce(OtlpHttpCollector collector, string path, string marker)
    {
        var hits = collector.Requests.Count(request =>
            string.Equals(request.Path, path, StringComparison.OrdinalIgnoreCase)
            && System.Text.Encoding.UTF8.GetString(request.Body).Contains(marker, StringComparison.Ordinal));
        Assert.True(hits == 1, $"Expected one {path} payload containing {marker}, found {hits}. Received {collector.Describe()}.");
    }

    private static void ApplyAspireEnvironment(string endpoint)
    {
        Environment.SetEnvironmentVariable("OTEL_EXPORTER_OTLP_ENDPOINT", endpoint);
        Environment.SetEnvironmentVariable("OTEL_EXPORTER_OTLP_PROTOCOL", "http/protobuf");
        Environment.SetEnvironmentVariable("OTEL_SERVICE_NAME", ServiceName);
    }

    private static Dictionary<string, string?> CaptureOtelEnvironment() => new(StringComparer.Ordinal)
    {
        ["OTEL_EXPORTER_OTLP_ENDPOINT"] = Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_ENDPOINT"),
        ["OTEL_EXPORTER_OTLP_PROTOCOL"] = Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_PROTOCOL"),
        ["OTEL_SERVICE_NAME"] = Environment.GetEnvironmentVariable("OTEL_SERVICE_NAME"),
    };

    private static void RestoreOtelEnvironment(IReadOnlyDictionary<string, string?> previous)
    {
        foreach (var (name, value) in previous)
        {
            Environment.SetEnvironmentVariable(name, value);
        }
    }

    private static void TryDelete(DirectoryInfo directory)
    {
        try
        {
            directory.Delete(recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
