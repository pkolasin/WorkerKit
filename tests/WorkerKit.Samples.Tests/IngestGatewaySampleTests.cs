using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using WorkerKit.Abstractions.Instances;
using WorkerKit.Abstractions.Workers;
using WorkerKit.Hosting;
using WorkerKit.Hosting.DependencyInjection;
using WorkerKit.Hosting.Ipc;
using WorkerKit.Hosting.Pipeline;
using WorkerKit.Samples.IngestGateway;

namespace WorkerKit.Samples.Tests;

public sealed class IngestGatewaySampleTests
{
    [Fact]
    public async Task IngestGateway_ingests_over_tcp_fans_out_dead_letters_bad_lines_supports_ipc_and_drains_on_shutdown()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "wk-gw-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        try
        {
            var builder = Host.CreateApplicationBuilder();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Workers:Shutdown:InputStopTimeout"] = "00:00:05",
                ["Workers:Shutdown:ShutdownDrainTimeout"] = "00:00:05",
                ["Workers:Instances:listener-a:Type"] = "tcp-listener",
                ["Workers:Instances:listener-a:Enabled"] = "true",
                ["Workers:Instances:listener-a:ListenAddress"] = "127.0.0.1",
                ["Workers:Instances:listener-a:Port"] = "0",
                ["Workers:Instances:listener-b:Type"] = "tcp-listener",
                ["Workers:Instances:listener-b:Enabled"] = "true",
                ["Workers:Instances:listener-b:ListenAddress"] = "127.0.0.1",
                ["Workers:Instances:listener-b:Port"] = "0",
                ["Ipc:Enabled"] = "true",
            });

            var instance = new TempInstanceContext(tempDir);
            builder.Services.AddSingleton<IInstanceContext>(instance);
            builder.Services.AddSingleton(WorkerKit.Abstractions.Identity.WorkerAppIdentity.FromAssembly(typeof(IngestGatewaySampleTests).Assembly));
            builder.Services.AddWorkerKitInfrastructure(builder.Configuration, httpHealthListener: false);
            builder.Services.AddSingleton<GatewaySink>();
            builder.Services.AddSingleton<GatewayQueues>();
            builder.Services.AddWorkerPipelineShutdown(builder.Configuration);
            builder.Services.AddWorkerStateObserver<GatewayStateObserver>();
            builder.Services.AddConfiguredWorkers(builder.Configuration, types =>
            {
                types.Add("tcp-listener", ctx => new TcpListenerWorker(ctx), TcpListenerWorker.ValidateConfiguration);
            });
            builder.Services.AddContinuousWorker<PrimaryOutputWorker>(builder.Configuration, "primary-output");
            builder.Services.AddContinuousWorker<SecondaryOutputWorker>(builder.Configuration, "secondary-output");

            using var host = builder.Build();
            var sink = host.Services.GetRequiredService<GatewaySink>();
            var queues = host.Services.GetRequiredService<GatewayQueues>();
            var ipcClient = host.Services.GetRequiredService<IpcClient>();
            var coordinator = host.Services.GetRequiredService<IWorkerShutdownCoordinator>();

            await host.StartAsync();

            // Wait until both listeners bind their ephemeral ports
            var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(5);
            while ((sink.BoundPorts.Count < 2) && DateTimeOffset.UtcNow < deadline)
            {
                await Task.Delay(20);
            }

            Assert.True(sink.BoundPorts.TryGetValue("listener-a", out var portA));
            Assert.True(sink.BoundPorts.TryGetValue("listener-b", out var portB));

            // Send valid lines and one BAD: poison line over TCP
            await SendLinesAsync(portA, ["hello-a1", "BAD:corrupt", "hello-a2"]);
            await SendLinesAsync(portB, ["hello-b1"]);

            // Wait for processing & dead-lettering
            deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(5);
            while ((sink.PrimaryProcessed.Count < 3 || queues.Primary.DeadLetteredCount < 1 || sink.SecondaryProcessed.Count < 4)
                && DateTimeOffset.UtcNow < deadline)
            {
                await Task.Delay(25);
            }

            Assert.Equal(3, sink.PrimaryProcessed.Count);
            Assert.Equal(1, queues.Primary.DeadLetteredCount);
            Assert.True(sink.SecondaryProcessed.Count >= 4);

            // Live status & runtime control over local IPC
            WorkerStatusDocument? status = null;
            deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(5);
            while (status is null && DateTimeOffset.UtcNow < deadline)
            {
                status = await ipcClient.TryGetStatusAsync();
                if (status is null) await Task.Delay(25);
            }

            Assert.NotNull(status);
            Assert.Contains(status!.Workers, w => w.Name == "listener-a" && w.State == "Running");
            Assert.Contains(status.Workers, w => w.Name == "primary-output" && w.State == "Running");

            var restartRes = await ipcClient.ControlAsync("listener-a", WorkerControlAction.Restart);
            Assert.Equal(WorkerControlOutcome.Applied, restartRes.Outcome);

            // Ordered two-phase shutdown drains both queues
            await host.StopAsync();
            Assert.True(coordinator.InputsStopped);
            Assert.True(coordinator.DrainCompleted);
            Assert.Equal(0, queues.Primary.Count);
            Assert.Equal(0, queues.Secondary.Count);
            Assert.NotEmpty(sink.StateEvents);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static async Task SendLinesAsync(int port, string[] lines)
    {
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", port);
        await using var stream = client.GetStream();
        await using var writer = new StreamWriter(stream, Encoding.UTF8) { AutoFlush = true };
        foreach (var line in lines)
        {
            await writer.WriteLineAsync(line);
        }
    }

    private sealed class TempInstanceContext(string root) : IInstanceContext
    {
        public string InstanceName => "default";
        public string InstallDirectory => root;
        public string InstanceDirectory => root;
        public string DataDirectory => Path.Combine(root, "data");
        public string LogDirectory => Path.Combine(root, "logs");
        public string TempDirectory => Path.Combine(root, "temp");
        public string ResolvePath(string path) => Path.IsPathRooted(path) ? path : Path.Combine(root, path);
        public void EnsureDirectories()
        {
            Directory.CreateDirectory(InstanceDirectory);
            Directory.CreateDirectory(DataDirectory);
            Directory.CreateDirectory(LogDirectory);
            Directory.CreateDirectory(TempDirectory);
        }
    }
}
