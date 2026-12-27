using WorkerKit.Abstractions.Workers;
using System.IO.Pipelines;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using WorkerKit.Abstractions.Instances;
using WorkerKit.Abstractions.Security;
using WorkerKit.Hosting;
using WorkerKit.Hosting.Health;
using WorkerKit.Testing;

namespace WorkerKit.Mcp.Tests;

public sealed class McpResourceTests
{
    [Fact]
    public async Task Resources_are_absent_until_they_are_registered()
    {
        await using var session = await ResourceSession.Start(app => app.Commands.AddMcp());

        var error = await Assert.ThrowsAsync<ModelContextProtocol.McpProtocolException>(
            () => session.Client.ListResourcesAsync().AsTask());
        Assert.Contains("resources/list", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Each_resource_can_be_listed_and_read()
    {
        const string secret = "super-secret-value";
        await using var session = await ResourceSession.Start(
            app => app.Commands.AddMcp(mcp => mcp.Resources.AddHealth().AddConfig().AddCommandCatalog().AddLogTail()),
            new Dictionary<string, string?>
            {
                ["Demo:Password"] = secret,
                ["Custom:Pin"] = "pin-value-9",
                ["Demo:Name"] = "visible-name",
                ["Health:PublisherPeriodSeconds"] = "60",
            });
        session.Tester.Services.GetRequiredService<IRedactor>().MarkKey("Custom:Pin");
        await WriteHealth(session, "Healthy");
        var logs = session.Tester.Services.GetRequiredService<IInstanceContext>().LogDirectory;
        var older = Path.Combine(logs, "worker-20261216.json");
        var newer = Path.Combine(logs, "worker-20261217.json");
        await File.WriteAllTextAsync(older, "old line\n");
        await File.WriteAllLinesAsync(newer, ["first", "password " + secret, "last"]);
        File.SetLastWriteTimeUtc(older, DateTime.UtcNow.AddHours(-2));
        File.SetLastWriteTimeUtc(newer, DateTime.UtcNow.AddHours(1));

        var listed = await session.Client.ListResourcesAsync();
        Assert.Equal(
            [
                McpResourceList.CommandsUri,
                McpResourceList.ConfigUri,
                McpResourceList.HealthUri,
                McpResourceList.LogTailUri,
            ],
            listed.Select(resource => resource.Uri).OrderBy(uri => uri, StringComparer.Ordinal).ToArray());

        var health = JsonDocument.Parse(await Text(session, McpResourceList.HealthUri));
        Assert.Equal("Healthy", health.RootElement.GetProperty("status").GetString());

        var config = await Text(session, McpResourceList.ConfigUri);
        Assert.Contains("****", config, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, config, StringComparison.Ordinal);
        Assert.DoesNotContain("pin-value-9", config, StringComparison.Ordinal);
        Assert.DoesNotContain("visible-name", config, StringComparison.Ordinal);
        Assert.Contains("Health:PublisherPeriodSeconds", config, StringComparison.Ordinal);

        var commands = JsonDocument.Parse(await Text(session, McpResourceList.CommandsUri));
        var names = commands.RootElement.GetProperty("tools").EnumerateArray().Select(tool => tool.GetProperty("name").GetString()).ToArray();
        Assert.Contains("health", names);
        Assert.Contains("version", names);
        Assert.Contains("check-config", names);

        var tail = await Text(session, McpResourceList.LogTailUri);
        Assert.Contains("last", tail, StringComparison.Ordinal);
        Assert.Contains("****", tail, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, tail, StringComparison.Ordinal);
        Assert.DoesNotContain("old line", tail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stale_or_missing_health_is_unknown()
    {
        await using var missing = await ResourceSession.Start(app =>
            app.Commands.AddMcp(mcp => mcp.Resources.AddHealth()));
        var missingBody = JsonDocument.Parse(await Text(missing, McpResourceList.HealthUri));
        Assert.Equal("Unknown", missingBody.RootElement.GetProperty("status").GetString());
        Assert.Equal("missing", missingBody.RootElement.GetProperty("reason").GetString());

        await using var stale = await ResourceSession.Start(app =>
            app.Commands.AddMcp(mcp => mcp.Resources.AddHealth()));
        await WriteHealth(stale, "Healthy", stale.Tester.Time.GetUtcNow().AddHours(-1));
        var staleBody = JsonDocument.Parse(await Text(stale, McpResourceList.HealthUri));
        Assert.Equal("Unknown", staleBody.RootElement.GetProperty("status").GetString());
        Assert.Equal("stale", staleBody.RootElement.GetProperty("reason").GetString());
        Assert.DoesNotContain("Healthy", staleBody.RootElement.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Log_tail_honors_the_line_limit_and_the_hard_cap()
    {
        await using var limited = await ResourceSession.Start(
            app => app.Commands.AddMcp(mcp => mcp.Resources.AddLogTail()),
            new Dictionary<string, string?> { ["Mcp:LogTailLines"] = "2" });
        WriteLines(limited, Enumerable.Range(0, 5).Select(index => "row-" + index).ToArray());
        var two = (await Text(limited, McpResourceList.LogTailUri)).Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n').Split('\n');
        Assert.Equal(["row-3", "row-4"], two);

        await using var capped = await ResourceSession.Start(
            app => app.Commands.AddMcp(mcp => mcp.Resources.AddLogTail()),
            new Dictionary<string, string?> { ["Mcp:LogTailLines"] = "5000" });
        WriteLines(capped, Enumerable.Range(0, 1001).Select(index => "line-" + index).ToArray());
        var lines = (await Text(capped, McpResourceList.LogTailUri))
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .TrimEnd('\n')
            .Split('\n');
        Assert.Equal(McpCommandOptions.MaxLogTailLines, lines.Length);
        Assert.Equal("line-1", lines[0]);
        Assert.Equal("line-1000", lines[^1]);
    }

    [Fact]
    public async Task Log_tail_is_not_listed_when_file_logging_is_disabled()
    {
        await using var session = await ResourceSession.Start(
            app => app.Commands.AddMcp(mcp => mcp.Resources.AddHealth().AddLogTail()),
            new Dictionary<string, string?> { ["LogFile:Enabled"] = "false" });

        var listed = await session.Client.ListResourcesAsync();
        Assert.Contains(listed, resource => resource.Uri == McpResourceList.HealthUri);
        Assert.DoesNotContain(listed, resource => resource.Uri == McpResourceList.LogTailUri);
    }

    [Fact]
    public async Task Workers_resource_reports_missing_and_then_fresh_document()
    {
        await using var session = await ResourceSession.Start(
            app => app.Commands.AddMcp(mcp => mcp.Resources.AddWorkers()),
            new Dictionary<string, string?>
            {
                ["Health:PublisherPeriodSeconds"] = "60",
            });

        var listed = await session.Client.ListResourcesAsync();
        Assert.Contains(listed, r => r.Uri == McpResourceList.WorkersUri);

        var missingResult = await session.Client.ReadResourceAsync(McpResourceList.WorkersUri);
        var missingText = Assert.IsType<TextResourceContents>(Assert.Single(missingResult.Contents)).Text;
        using (var missingJson = JsonDocument.Parse(missingText))
        {
            Assert.False(missingJson.RootElement.GetProperty("available").GetBoolean());
            Assert.Equal("missing", missingJson.RootElement.GetProperty("reason").GetString());
        }

        var instance = session.Tester.Services.GetRequiredService<IInstanceContext>();
        var doc = new WorkerStatusDocument
        {
            Status = "Healthy",
            Timestamp = DateTimeOffset.UtcNow.ToString("O"),
            PublisherPeriodSeconds = 60,
            Instance = instance.InstanceName,
            Version = "1.0.0",
            Workers =
            [
                new WorkerStatusEntry
                {
                    Name = "listener-1",
                    Kind = "Continuous",
                    Type = "tcp",
                    State = "Running",
                    Since = DateTimeOffset.UtcNow.ToString("O"),
                },
            ],
        };
        await WorkerStatusFile.WriteAsync(WorkerStatusFile.GetPath(instance), doc, CancellationToken.None);

        var freshResult = await session.Client.ReadResourceAsync(McpResourceList.WorkersUri);
        var freshText = Assert.IsType<TextResourceContents>(Assert.Single(freshResult.Contents)).Text;
        using var freshJson = JsonDocument.Parse(freshText);
        Assert.Equal("Healthy", freshJson.RootElement.GetProperty("status").GetString());
        Assert.Equal("listener-1", freshJson.RootElement.GetProperty("workers")[0].GetProperty("name").GetString());
    }

    private static async Task WriteHealth(ResourceSession session, string status, DateTimeOffset? timestamp = null)
    {
        var value = status == "Unhealthy" ? Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Unhealthy : Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Healthy;
        var report = new Microsoft.Extensions.Diagnostics.HealthChecks.HealthReport(
            new Dictionary<string, Microsoft.Extensions.Diagnostics.HealthChecks.HealthReportEntry>
            {
                ["self"] = new(value, "process is running", TimeSpan.FromMilliseconds(1), null, null),
            },
            TimeSpan.FromMilliseconds(1));
        var document = HealthReportFile.Create(
            report,
            "default",
            "1.0.0",
            timestamp ?? session.Tester.Time.GetUtcNow(),
            60,
            new PlainRedactor());
        await HealthReportFile.WriteAsync(
            Path.Combine(session.Tester.InstanceDirectory, HealthReportFile.FileName),
            document,
            CancellationToken.None);
    }

    private static void WriteLines(ResourceSession session, string[] lines)
    {
        var logs = session.Tester.Services.GetRequiredService<IInstanceContext>().LogDirectory;
        File.WriteAllLines(Path.Combine(logs, "worker-20261217.json"), lines);
    }

    private static async Task<string> Text(ResourceSession session, string uri)
    {
        var result = await session.Client.ReadResourceAsync(uri);
        return ((TextResourceContents)result.Contents[0]).Text;
    }

    private sealed class PlainRedactor : IRedactor
    {
        public bool IsSecretKey(string key) => false;

        public void MarkKey(string key)
        {
        }

        public void MarkValue(string value)
        {
        }

        public string Mask(string? value) => value ?? "";

        public string Redact(string? text) => text ?? "";
    }

    private sealed class ResourceSession : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop;
        private readonly Task _server;

        private ResourceSession(WorkerAppTester tester, McpClient client, Task server, CancellationTokenSource stop)
        {
            Tester = tester;
            Client = client;
            _server = server;
            _stop = stop;
        }

        public WorkerAppTester Tester { get; }

        public McpClient Client { get; }

        public static async Task<ResourceSession> Start(
            Action<WorkerAppBuilder> configure,
            IReadOnlyDictionary<string, string?>? settings = null)
        {
            var builder = WorkerAppTester.Create<McpResourceTests>().ConfigureApp(configure);
            if (settings is not null)
            {
                builder.UseSettings(settings);
            }

            var tester = builder.Build();
            var options = tester.Services.GetRequiredService<IOptions<McpCommandOptions>>().Value;
            var scopes = tester.Services.GetRequiredService<IServiceScopeFactory>();
            var tools = McpToolCatalog.Create(tester.Commands.Catalog, options, scopes, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
            var resources = McpResourceCatalog.Create(options, tester.Commands.Catalog, scopes);
            var stop = new CancellationTokenSource();
            var clientToServer = new Pipe();
            var serverToClient = new Pipe();
            var server = McpServerRunner.RunAsync(
                tools,
                clientToServer.Reader.AsStream(),
                serverToClient.Writer.AsStream(),
                "WorkerKit",
                "0.1.1",
                null,
                stop.Token,
                resources);
            var client = await McpClient.CreateAsync(new StreamClientTransport(
                clientToServer.Writer.AsStream(),
                serverToClient.Reader.AsStream()));
            return new ResourceSession(tester, client, server, stop);
        }

        public async ValueTask DisposeAsync()
        {
            await Client.DisposeAsync();
            _stop.Cancel();
            try
            {
                await _server;
            }
            catch (OperationCanceledException)
            {
            }

            _stop.Dispose();
            await Tester.DisposeAsync();
        }
    }
}
