using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using WorkerKit.Abstractions.Workers;

namespace WorkerKit.Hosting.AspNetCore.Tests;

public sealed class WorkerWebStatusEndpointTests
{
    [Fact]
    public async Task MapWorkerKitStatus_defaults_to_SummaryOnly_and_returns_503_when_Faulted()
    {
        using var dir = new TempInstanceDir();
        string[] args = ["run", "--instance-dir", dir.Path];

        var builder = WorkerWebHost.CreateBuilder(args);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.AddWorkerKitWebHost(args, options => options.OperatingSystemIntegration = false);

        var app = builder.Build();
        app.MapWorkerKitStatus();

        var reporter = app.Services.GetRequiredService<IWorkerStatusReporter>();
        reporter.Register("stream-in", WorkerKind.Continuous, "tcp");
        reporter.SetState("stream-in", WorkerState.Running);

        var (baseAddress, cts, runTask) = await TestServerHelper.StartEphemeralAsync(app);
        try
        {
            using var client = new HttpClient { BaseAddress = baseAddress };
            var ok = await client.GetAsync("/status");
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            using var okDoc = JsonDocument.Parse(await ok.Content.ReadAsStringAsync());
            Assert.Equal("Healthy", okDoc.RootElement.GetProperty("status").GetString());
            Assert.False(okDoc.RootElement.TryGetProperty("workers", out _));

            reporter.SetState("stream-in", WorkerState.Faulted, "lost socket");
            var fail = await client.GetAsync("/status");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, fail.StatusCode);
            using var failDoc = JsonDocument.Parse(await fail.Content.ReadAsStringAsync());
            Assert.Equal("Unhealthy", failDoc.RootElement.GetProperty("status").GetString());
        }
        finally
        {
            await TestServerHelper.StopAsync(cts, runTask);
        }
    }

    [Fact]
    public async Task MapWorkerKitStatus_Detailed_returns_workers_array()
    {
        using var dir = new TempInstanceDir();
        string[] args = ["run", "--instance-dir", dir.Path];

        var builder = WorkerWebHost.CreateBuilder(args);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.AddWorkerKitWebHost(args, options => options.OperatingSystemIntegration = false);

        var app = builder.Build();
        app.MapWorkerKitHealth(options =>
        {
            options.MapStatus = true;
            options.DetailMode = HealthDetailMode.Detailed;
        });

        var reporter = app.Services.GetRequiredService<IWorkerStatusReporter>();
        reporter.Register("serial-1", WorkerKind.Continuous, "serial");
        reporter.SetState("serial-1", WorkerState.Degraded, "no frames");

        var (baseAddress, cts, runTask) = await TestServerHelper.StartEphemeralAsync(app);
        try
        {
            using var client = new HttpClient { BaseAddress = baseAddress };
            var response = await client.GetAsync("/status");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("Degraded", doc.RootElement.GetProperty("status").GetString());
            var workers = doc.RootElement.GetProperty("workers");
            Assert.Equal(1, workers.GetArrayLength());
            Assert.Equal("serial-1", workers[0].GetProperty("name").GetString());
            Assert.Equal("Degraded", workers[0].GetProperty("state").GetString());
        }
        finally
        {
            await TestServerHelper.StopAsync(cts, runTask);
        }
    }
}
