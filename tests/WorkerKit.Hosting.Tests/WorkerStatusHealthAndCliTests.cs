using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using WorkerKit.Abstractions.Commands;
using WorkerKit.Abstractions.Identity;
using WorkerKit.Abstractions.Instances;
using WorkerKit.Abstractions.Options;
using WorkerKit.Abstractions.Security;
using WorkerKit.Abstractions.Workers;
using WorkerKit.Hosting.Cli;
using WorkerKit.Hosting.Cli.Handlers;
using WorkerKit.Hosting.Health;

namespace WorkerKit.Hosting.Tests;

public sealed class WorkerStatusHealthAndCliTests
{
    [Fact]
    public async Task WorkerStatusHealthCheck_maps_states_correctly()
    {
        await using var registry = new WorkerStatusRegistry(TimeProvider.System);
        var check = new WorkerStatusHealthCheck(registry);

        var empty = await check.CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(HealthStatus.Healthy, empty.Status);

        registry.Register("w1", WorkerKind.Continuous);
        registry.SetState("w1", WorkerState.Running);
        registry.Register("w2", WorkerKind.Continuous);
        registry.SetState("w2", WorkerState.Disabled);
        Assert.Equal(HealthStatus.Healthy, (await check.CheckHealthAsync(new HealthCheckContext())).Status);

        registry.SetState("w1", WorkerState.Degraded, "slow");
        Assert.Equal(HealthStatus.Degraded, (await check.CheckHealthAsync(new HealthCheckContext())).Status);

        registry.SetState("w1", WorkerState.Faulted, "down");
        Assert.Equal(HealthStatus.Unhealthy, (await check.CheckHealthAsync(new HealthCheckContext())).Status);
    }

    [Fact]
    public async Task WorkerStatusFile_and_FileWorkerStatusReader_handle_fresh_unhealthy_missing_stale_and_corrupt()
    {
        var dir = Directory.CreateTempSubdirectory("wk-workers-file");
        try
        {
            var instance = new StubInstanceContext("inst-1", dir.FullName);
            var health = new HealthOptions { PublisherPeriodSeconds = 10, FileStaleMultiplier = 3 };
            var now = new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);
            var path = WorkerStatusFile.GetPath(instance);

            // Missing -> 2
            var missing = WorkerStatusFile.Evaluate(path, health, now);
            Assert.Equal(WorkerStatusReadKind.Missing, missing.Kind);
            Assert.Equal(HealthExitCodes.Missing, missing.ExitCode);

            // Fresh Healthy -> 0
            await using var registry = new WorkerStatusRegistry(TimeProvider.System);
            registry.Register("tcp-a", WorkerKind.Continuous, "tcp");
            registry.SetState("tcp-a", WorkerState.Running);
            var doc = WorkerStatusFile.Create(registry.Snapshot(), "inst-1", "1.0.0", now, 10);
            await WorkerStatusFile.WriteAsync(path, doc, CancellationToken.None);

            var fresh = WorkerStatusFile.Evaluate(path, health, now.AddSeconds(5));
            Assert.Equal(WorkerStatusReadKind.Fresh, fresh.Kind);
            Assert.Equal(HealthExitCodes.Ok, fresh.ExitCode);
            Assert.Single(fresh.Document!.Workers);

            // Stale -> 3
            var stale = WorkerStatusFile.Evaluate(path, health, now.AddSeconds(60));
            Assert.Equal(WorkerStatusReadKind.Stale, stale.Kind);
            Assert.Equal(HealthExitCodes.Stale, stale.ExitCode);

            // Fresh Unhealthy -> 1
            registry.SetState("tcp-a", WorkerState.Faulted, "boom");
            var unhealthyDoc = WorkerStatusFile.Create(registry.Snapshot(), "inst-1", "1.0.0", now, 10);
            await WorkerStatusFile.WriteAsync(path, unhealthyDoc, CancellationToken.None);
            var unhealthy = WorkerStatusFile.Evaluate(path, health, now.AddSeconds(1));
            Assert.Equal(WorkerStatusReadKind.Fresh, unhealthy.Kind);
            Assert.Equal(HealthExitCodes.Unhealthy, unhealthy.ExitCode);

            // Corrupt -> 4
            await File.WriteAllTextAsync(path, "{not-valid-json");
            var corrupt = WorkerStatusFile.Evaluate(path, health, now);
            Assert.Equal(WorkerStatusReadKind.Unreadable, corrupt.Kind);
            Assert.Equal(HealthExitCodes.Unreadable, corrupt.ExitCode);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task WorkersHandler_uses_IWorkerStatusReader_and_writes_json_payload()
    {
        var doc = new WorkerStatusDocument
        {
            Status = "Healthy",
            Timestamp = "2026-12-27T12:00:00.0000000Z",
            PublisherPeriodSeconds = 15,
            Instance = "prod",
            Version = "1.0.0",
            Workers =
            [
                new WorkerStatusEntry
                {
                    Name = "listener-a",
                    Kind = "Continuous",
                    Type = "tcp",
                    State = "Running",
                    Since = "2026-12-27T11:59:00.0000000Z",
                },
            ],
        };
        var reader = new StubReader(new WorkerStatusReadResult(
            WorkerStatusReadKind.Fresh, doc, TimeSpan.Zero, TimeSpan.FromSeconds(45), "OK", HealthExitCodes.Ok));

        var jsonOut = new JsonCommandOutput();
        var writer = new StringWriter();
        int code;
        using (CommandOutputScope.Begin(jsonOut))
        {
            var routing = new RoutingCommandOutput(new WriterCommandOutput(new StringWriter(), new StringWriter()));
            code = await new WorkersHandler(routing, reader).ExecuteAsync();
        }

        jsonOut.Flush(writer, code);
        Assert.Equal(HealthExitCodes.Ok, code);
        using var parsed = JsonDocument.Parse(writer.ToString());
        Assert.Equal("Healthy", parsed.RootElement.GetProperty("data").GetProperty("status").GetString());
        Assert.Equal("listener-a", parsed.RootElement.GetProperty("data").GetProperty("workers")[0].GetProperty("name").GetString());
    }

    [Fact]
    public async Task Portless_HealthEndpointWorker_serves_live_status_endpoint()
    {
        var port = FreePort();
        var listenUrl = $"http://127.0.0.1:{port}/";
        var install = Directory.CreateTempSubdirectory("wk-status-install");
        var instanceDir = Directory.CreateTempSubdirectory("wk-status-instance");

        try
        {
            using var host = WorkerHostBuilder.Create(
                ["run", "--instance-dir", instanceDir.FullName, "--instance", "status-probe"],
                contentRoot: install.FullName,
                environmentName: "Production",
                configure: builder =>
                {
                    builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Health:ListenUrl"] = listenUrl,
                    });
                }).Build();

            var reporter = host.Services.GetRequiredService<IWorkerStatusReporter>();
            reporter.Register("listener-a", WorkerKind.Continuous, "tcp");
            reporter.SetState("listener-a", WorkerState.Running);

            await host.StartAsync();
            try
            {
                using var client = new HttpClient { BaseAddress = new Uri(listenUrl), Timeout = TimeSpan.FromSeconds(10) };
                var okResp = await GetWhenListeningAsync(client, "/status");
                Assert.Equal(HttpStatusCode.OK, okResp.StatusCode);
                using var okJson = JsonDocument.Parse(await okResp.Content.ReadAsStringAsync());
                Assert.Equal("Healthy", okJson.RootElement.GetProperty("status").GetString());
                Assert.Equal("listener-a", okJson.RootElement.GetProperty("workers")[0].GetProperty("name").GetString());

                reporter.SetState("listener-a", WorkerState.Faulted, "disconnected");
                var failResp = await client.GetAsync("/status");
                Assert.Equal(HttpStatusCode.ServiceUnavailable, failResp.StatusCode);
                using var failJson = JsonDocument.Parse(await failResp.Content.ReadAsStringAsync());
                Assert.Equal("Unhealthy", failJson.RootElement.GetProperty("status").GetString());
            }
            finally
            {
                await host.StopAsync();
            }
        }
        finally
        {
            install.Delete(recursive: true);
            instanceDir.Delete(recursive: true);
        }
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task<HttpResponseMessage> GetWhenListeningAsync(HttpClient client, string path)
    {
        for (var i = 0; i < 40; i++)
        {
            try
            {
                return await client.GetAsync(path);
            }
            catch (HttpRequestException)
            {
                await Task.Delay(50);
            }
        }

        return await client.GetAsync(path);
    }

    private sealed class StubReader(WorkerStatusReadResult result) : IWorkerStatusReader
    {
        public Task<WorkerStatusReadResult> ReadAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(result);
    }

    private sealed class StubInstanceContext(string name, string dir) : IInstanceContext
    {
        public string InstanceName => name;
        public string InstanceDirectory => dir;
        public string DataDirectory => dir;
        public string LogDirectory => dir;
        public string InstallDirectory => dir;
        public string StateDirectory => dir;
        public string TempDirectory => dir;
        public bool IsDefault => false;
        public string ResolvePath(string relativePath) => Path.Combine(dir, relativePath);
    }
}
