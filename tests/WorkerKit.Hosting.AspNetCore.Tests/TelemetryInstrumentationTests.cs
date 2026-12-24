using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Hosting;
using OpenTelemetry;
using OpenTelemetry.Trace;
using WorkerKit.Hosting.Telemetry;

namespace WorkerKit.Hosting.AspNetCore.Tests;

public sealed class TelemetryInstrumentationTests
{
    [Fact]
    public async Task AspNetCore_instrumentation_filters_health_endpoints_and_traces_normal_routes()
    {
        using var dir = new TempInstanceDir();
        string[] args = ["run", "--instance-dir", dir.Path];
        var captured = new ConcurrentBag<Activity>();

        var builder = WorkerWebHost.CreateBuilder(args);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.AddWorkerKitWebHost(args, options =>
        {
            options.OperatingSystemIntegration = false;
        });
        builder.ConfigureWorkerTracing(tracing => tracing.AddProcessor(new CollectingProcessor(captured)));

        var app = builder.Build();
        app.MapWorkerKitHealth();
        app.MapGet("/ping", () => "pong");

        var (baseAddress, cts, runTask) = await TestServerHelper.StartEphemeralAsync(app);
        try
        {
            using var client = new HttpClient { BaseAddress = baseAddress };

            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/ping")).StatusCode);

            // Give the synchronous processor a brief moment to record completed server spans.
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (!captured.Any(a => a.Kind == ActivityKind.Server) && DateTime.UtcNow < deadline)
            {
                await Task.Delay(50);
            }

            var serverSpans = captured.Where(a => a.Kind == ActivityKind.Server).ToArray();
            Assert.NotEmpty(serverSpans);
            Assert.Contains(serverSpans, span =>
                string.Equals(span.GetTagItem("url.path")?.ToString(), "/ping", StringComparison.Ordinal)
                || string.Equals(span.GetTagItem("http.target")?.ToString(), "/ping", StringComparison.Ordinal)
                || span.DisplayName.Contains("/ping", StringComparison.Ordinal));
            Assert.DoesNotContain(serverSpans, span =>
                (span.GetTagItem("url.path")?.ToString()?.StartsWith("/health", StringComparison.OrdinalIgnoreCase) == true)
                || (span.GetTagItem("http.target")?.ToString()?.StartsWith("/health", StringComparison.OrdinalIgnoreCase) == true));
        }
        finally
        {
            await TestServerHelper.StopAsync(cts, runTask);
        }
    }

    [Fact]
    public async Task Telemetry_can_be_disabled_explicitly()
    {
        using var dir = new TempInstanceDir();
        string[] args = ["run", "--instance-dir", dir.Path];
        var captured = new ConcurrentBag<Activity>();

        var builder = WorkerWebHost.CreateBuilder(args);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.AddWorkerKitWebHost(args, options =>
        {
            options.OperatingSystemIntegration = false;
            options.EnableTelemetry = false;
        });
        builder.ConfigureWorkerTracing(tracing => tracing.AddProcessor(new CollectingProcessor(captured)));

        var app = builder.Build();
        Assert.Null(app.Services.GetService<WorkerKit.Hosting.Telemetry.TelemetryPipeline>());
        app.MapGet("/ping", () => "pong");

        var (baseAddress, cts, runTask) = await TestServerHelper.StartEphemeralAsync(app);
        try
        {
            using var client = new HttpClient { BaseAddress = baseAddress };
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/ping")).StatusCode);
            await Task.Delay(300);
            Assert.Empty(captured);
        }
        finally
        {
            await TestServerHelper.StopAsync(cts, runTask);
        }
    }

    [Fact]
    public async Task Telemetry_pipeline_is_registered_by_default()
    {
        using var dir = new TempInstanceDir();
        string[] args = ["modules", "--instance-dir", dir.Path];
        var builder = WorkerWebHost.CreateBuilder(args);
        builder.AddWorkerKitWebHost(args, options => options.OperatingSystemIntegration = false);
        var app = builder.Build();
        try
        {
            Assert.NotNull(app.Services.GetService<WorkerKit.Hosting.Telemetry.TelemetryPipeline>());
        }
        finally
        {
            await app.DisposeAsync();
        }
    }

    private sealed class CollectingProcessor(ConcurrentBag<Activity> target) : BaseProcessor<Activity>
    {
        public override void OnEnd(Activity data) => target.Add(data);
    }
}
