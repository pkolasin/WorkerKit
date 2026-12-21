using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using WorkerKit.Abstractions.Instances;
using WorkerKit.Hosting.Telemetry;

namespace WorkerKit.Hosting.Tests;

public sealed class TelemetryHooksTests
{
    [Fact]
    public void AddActivitySource_and_AddMeter_on_the_builder_record_separate_names()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.AddActivitySource(" traces.only ");
        builder.AddMeter(" meters.only ");
        builder.AddTelemetrySource(" both.names ");

        var registry = TelemetrySourceRegistry.Find(builder.Services);
        Assert.NotNull(registry);
        Assert.Equal(["both.names"], registry.Names);
        Assert.Equal(["traces.only", "both.names"], registry.ActivitySourceNames);
        Assert.Equal(["meters.only", "both.names"], registry.MeterNames);
    }

    [Fact]
    public void AddActivitySource_and_AddMeter_on_the_service_collection_record_separate_names()
    {
        var services = new ServiceCollection();
        services.AddActivitySource("services.traces");
        services.AddMeter("services.meters");

        var registry = TelemetrySourceRegistry.Find(services);
        Assert.NotNull(registry);
        Assert.Empty(registry.Names);
        Assert.Equal(["services.traces"], registry.ActivitySourceNames);
        Assert.Equal(["services.meters"], registry.MeterNames);
    }

    [Fact]
    public void Activity_source_registered_after_AddWorkerDefaults_is_subscribed()
    {
        const string sourceName = "tests.telemetry.late-source";
        var builder = CreateTelemetryBuilder();
        builder.AddActivitySource(sourceName);
        using var host = builder.Build();
        _ = host.Services.GetRequiredService<TracerProvider>();

        using var source = new ActivitySource(sourceName);
        using var activity = source.StartActivity("late");
        Assert.NotNull(activity);
    }

    [Fact]
    public void Service_collection_activity_source_registered_after_AddWorkerDefaults_is_subscribed()
    {
        const string sourceName = "tests.telemetry.late-services-source";
        var builder = CreateTelemetryBuilder();
        builder.Services.AddActivitySource(sourceName);
        using var host = builder.Build();
        _ = host.Services.GetRequiredService<TracerProvider>();

        using var source = new ActivitySource(sourceName);
        using var activity = source.StartActivity("late-services");
        Assert.NotNull(activity);
    }

    [Fact]
    public void Meter_registered_after_AddWorkerDefaults_is_subscribed()
    {
        const string meterName = "tests.telemetry.late-meter";
        var observed = 0L;
        var builder = CreateTelemetryBuilder();
        builder.ConfigureWorkerMetrics(metrics => metrics.AddReader(new BaseExportingMetricReader(new CountingExporter(() => observed++))));
        builder.AddMeter(meterName);
        using var host = builder.Build();
        var provider = host.Services.GetRequiredService<MeterProvider>();

        using var meter = new Meter(meterName);
        var counter = meter.CreateCounter<long>("late.counter");
        counter.Add(1);
        provider.ForceFlush();
        Assert.True(observed > 0);
    }

    [Fact]
    public void Service_collection_meter_registered_after_AddWorkerDefaults_is_subscribed()
    {
        const string meterName = "tests.telemetry.late-services-meter";
        var observed = 0L;
        var builder = CreateTelemetryBuilder();
        builder.ConfigureWorkerMetrics(metrics => metrics.AddReader(new BaseExportingMetricReader(new CountingExporter(() => observed++))));
        builder.Services.AddMeter(meterName);
        using var host = builder.Build();
        var provider = host.Services.GetRequiredService<MeterProvider>();

        using var meter = new Meter(meterName);
        meter.CreateCounter<long>("late.services.counter").Add(1);
        provider.ForceFlush();
        Assert.True(observed > 0);
    }

    [Fact]
    public void ConfigureWorkerTracing_and_ConfigureWorkerMetrics_callbacks_run()
    {
        var tracing = false;
        var metrics = false;
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddOpenTelemetry().WithTracing().WithMetrics();
        builder.ConfigureWorkerTracing(_ => tracing = true);
        builder.Services.ConfigureWorkerMetrics(_ => metrics = true);
        using var host = builder.Build();
        _ = host.Services.GetRequiredService<TracerProvider>();
        _ = host.Services.GetRequiredService<MeterProvider>();

        Assert.True(tracing);
        Assert.True(metrics);
    }

    [Fact]
    public void Builder_ConfigureWorkerTracing_and_ConfigureWorkerMetrics_callbacks_run()
    {
        var tracing = false;
        var metrics = false;
        var builder = CreateTelemetryBuilder();
        builder.ConfigureWorkerTracing(_ => tracing = true);
        builder.ConfigureWorkerMetrics(_ => metrics = true);
        using var host = builder.Build();
        _ = host.Services.GetRequiredService<TracerProvider>();
        _ = host.Services.GetRequiredService<MeterProvider>();

        Assert.True(tracing);
        Assert.True(metrics);
    }

    [Fact]
    public void Aspire_style_UseOtlpExporter_coexists_with_AddWorkerDefaults()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"] = "http://127.0.0.1:9";
        builder.Services.AddOpenTelemetry().UseOtlpExporter();
        builder.Services.AddOpenTelemetry();
        var instance = new StubInstance();
        builder.Services.AddSingleton<IInstanceContext>(instance);
        builder.AddWorkerDefaults(instance);

        using var host = builder.Build();
        _ = host.Services.GetRequiredService<TracerProvider>();
        _ = host.Services.GetRequiredService<MeterProvider>();
        Assert.True(host.Services.GetRequiredService<TelemetryPipeline>().OtlpExporterEnabled);
        Assert.True(OtlpExporterRegistration.IsConfigured(builder.Services));
    }

    [Fact]
    public void AddTelemetrySource_still_subscribes_when_registered_before_AddWorkerDefaults()
    {
        const string sourceName = "tests.telemetry.combined";
        var builder = Host.CreateApplicationBuilder();
        builder.AddTelemetrySource(sourceName);
        var instance = new StubInstance();
        builder.Services.AddSingleton<IInstanceContext>(instance);
        builder.AddWorkerDefaults(instance);
        using var host = builder.Build();
        _ = host.Services.GetRequiredService<TracerProvider>();

        using var source = new ActivitySource(sourceName);
        using var activity = source.StartActivity("combined");
        Assert.NotNull(activity);
    }

    private static HostApplicationBuilder CreateTelemetryBuilder()
    {
        var builder = Host.CreateApplicationBuilder();
        var instance = new StubInstance();
        builder.Services.AddSingleton<IInstanceContext>(instance);
        builder.AddWorkerDefaults(instance);
        return builder;
    }

    private sealed class StubInstance : IInstanceContext
    {
        public string InstanceName => "default";

        public string InstallDirectory => AppContext.BaseDirectory;

        public string InstanceDirectory => AppContext.BaseDirectory;

        public string LogDirectory => AppContext.BaseDirectory;

        public string DataDirectory => AppContext.BaseDirectory;

        public string TempDirectory => AppContext.BaseDirectory;

        public string ResolvePath(string path) => path;
    }

    private sealed class CountingExporter(Action onExport) : BaseExporter<Metric>
    {
        public override ExportResult Export(in Batch<Metric> batch)
        {
            onExport();
            return ExportResult.Success;
        }
    }
}
