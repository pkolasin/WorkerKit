using System.IO.Pipelines;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Serilog.Core;
using Serilog.Events;
using WorkerKit.Abstractions.Commands;
using WorkerKit.Hosting;
using WorkerKit.Hosting.Logging;
using WorkerKit.Hosting.Telemetry;
using WorkerKit.Logging.Serilog;
using WorkerKit.Mcp;
using WorkerKit.Testing;

namespace WorkerKit.Logging.Serilog.Tests;

public sealed class SerilogLoggingTests
{
    [Fact]
    public void File_is_written_in_the_instance_directory_as_compact_json()
    {
        var root = NewRoot();
        using var host = CreateHost(root);
        host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("probe").LogInformation("Hello {Name}", "World");
        Flush(host);

        var location = host.Services.GetRequiredService<ILogFileLocation>();
        Assert.True(location.IsEnabled);
        Assert.Equal("serilog", location.Writer);
        Assert.Equal(Path.Combine(root, "logs"), location.Directory);
        Assert.Matches(location.FilePattern, "worker-" + DateTime.Now.ToString("yyyyMMdd") + ".json");

        var lines = ReadOwnLines(root);
        host.Dispose();

        Assert.NotEmpty(lines);
        var document = JsonDocument.Parse(lines.First(line => line.Contains("Hello", StringComparison.Ordinal))).RootElement;
        Assert.Contains("Hello", document.GetProperty("@m").GetString(), StringComparison.Ordinal);
        Assert.Equal("World", document.GetProperty("Name").GetString());
        Assert.False(string.IsNullOrEmpty(document.GetProperty("Application").GetString()));
        Assert.Equal("default", document.GetProperty("Instance").GetString());
        Assert.True(Directory.Exists(Path.Combine(root, "logs")));
    }

    [Fact]
    public void Disabled_file_logging_skips_the_file_and_clears_the_location()
    {
        var root = NewRoot();
        using var host = CreateHost(root, ("LogFile:Enabled", "false"));
        host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("probe").LogInformation("disabled-line");
        Flush(host);
        var location = host.Services.GetRequiredService<ILogFileLocation>();
        Assert.False(location.IsEnabled);
        host.Dispose();
        Assert.Empty(ReadOwnLines(root));
    }

    [Fact]
    public async Task Scope_run_skips_cli_commands_and_keeps_the_location_readable()
    {
        await using var tester = WorkerAppTester.Create<SerilogLoggingTests>()
            .UseSetting("LogFile:Scope", "Run")
            .ConfigureApp(app =>
            {
                app.AddWorkerSerilog();
                app.Commands.Add<MarkerCommand>();
            })
            .Build();
        var result = await tester.RunCommandAsync("marker");
        Assert.Equal(0, result.ExitCode);
        Assert.DoesNotContain("stderr-log-marker", string.Join('\n', ReadOwnLines(tester.InstanceDirectory)), StringComparison.Ordinal);

        var location = tester.Services.GetRequiredService<ILogFileLocation>();
        Assert.True(location.IsEnabled);
        Assert.False(string.IsNullOrEmpty(location.Directory));
        Assert.False(string.IsNullOrEmpty(location.FilePattern));

        var root = NewRoot();
        using var host = CreateHost(root, ("LogFile:Scope", "Run"));
        host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("probe").LogInformation("run-line");
        Flush(host);
        host.Dispose();
        Assert.Contains(ReadOwnLines(root), line => line.Contains("run-line", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Default_console_sink_writes_to_standard_error_outside_run()
    {
        await AssertConsoleGoesToStandardError(configureSerilogSection: false);
    }

    [Fact]
    public async Task Configured_console_sink_writes_to_standard_error_outside_run()
    {
        await AssertConsoleGoesToStandardError(configureSerilogSection: true);
    }

    [Fact]
    public async Task Log_tail_reads_serilog_files_through_the_location()
    {
        await using var session = await ResourceSession.Start(app =>
        {
            app.AddWorkerSerilog();
            app.Commands.AddMcp(mcp => mcp.Resources.AddLogTail());
        });
        session.Tester.Services.GetRequiredService<ILoggerFactory>().CreateLogger("probe").LogInformation("tail-marker-line");
        Flush(session.Tester.Host);
        var tail = await Text(session, McpResourceList.LogTailUri);
        Assert.Contains("tail-marker-line", tail, StringComparison.Ordinal);
        Assert.Contains("Application", tail, StringComparison.Ordinal);
    }

    [Fact]
    public void Built_in_file_provider_is_not_registered()
    {
        var root = NewRoot();
        using var host = CreateHost(root);
        var providers = host.Services.GetServices<ILoggerProvider>().Select(provider => provider.GetType().Name).ToArray();
        Assert.DoesNotContain("FileLoggerProvider", providers);
        Assert.DoesNotContain("ConsoleLoggerProvider", providers);
        host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("probe").LogInformation("once-only");
        Flush(host);
        host.Dispose();
        Assert.Equal(1, ReadOwnLines(root).Count(line => line.Contains("once-only", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task OpenTelemetry_exports_each_log_entry_once()
    {
        var bodies = new List<byte[]>();
        using var listener = StartCollector(bodies);
        var endpoint = listener.Prefixes.Single().TrimEnd('/');
        var root = NewRoot();
        using var host = WorkerHostBuilder.Create(
            [],
            contentRoot: root,
            environmentName: "Production",
            operatingSystemIntegration: false,
            enableTelemetry: true,
            configureHost: builder =>
            {
                builder.Configuration.AddInMemoryCollection(
                [
                    new KeyValuePair<string, string?>("OTEL_EXPORTER_OTLP_ENDPOINT", endpoint),
                    new KeyValuePair<string, string?>("OTEL_EXPORTER_OTLP_PROTOCOL", "http/protobuf"),
                    new KeyValuePair<string, string?>("Logging:LogLevel:Default", "Information"),
                ]);
                builder.AddWorkerSerilog();
            }).Build();

        var providers = host.Services.GetServices<ILoggerProvider>().Select(provider => provider.GetType().FullName ?? "").ToArray();
        Assert.Contains(providers, name => name.Contains("OpenTelemetry", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(providers, name => name.Contains("FileLoggerProvider", StringComparison.Ordinal));

        const string marker = "otlp-once-marker-7f3a";
        host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("probe").LogInformation(marker);
        Flush(host);
        TelemetryShutdown.EnsureStarted(host.Services);
        TelemetryShutdown.Flush(host.Services);
        host.Dispose();

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && CountRequestsContaining(bodies, marker) == 0)
        {
            await Task.Delay(50);
        }

        Assert.Equal(1, CountRequestsContaining(bodies, marker));
    }

    [Fact]
    public void Serilog_minimum_level_and_override_are_honored()
    {
        var root = NewRoot();
        using var host = CreateHost(
            root,
            ("Serilog:MinimumLevel:Default", "Warning"),
            ("Serilog:MinimumLevel:Override:Quiet.Category", "Error"));
        var factory = host.Services.GetRequiredService<ILoggerFactory>();
        factory.CreateLogger("Loud.Category").LogInformation("info-dropped");
        factory.CreateLogger("Loud.Category").LogWarning("warn-kept");
        factory.CreateLogger("Quiet.Category").LogWarning("quiet-dropped");
        factory.CreateLogger("Quiet.Category").LogError("quiet-kept");
        Flush(host);
        host.Dispose();
        var text = string.Join('\n', ReadOwnLines(root));
        Assert.DoesNotContain("info-dropped", text, StringComparison.Ordinal);
        Assert.Contains("warn-kept", text, StringComparison.Ordinal);
        Assert.DoesNotContain("quiet-dropped", text, StringComparison.Ordinal);
        Assert.Contains("quiet-kept", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Flusher_writes_buffered_entries_before_the_host_stops()
    {
        var root = NewRoot();
        using var host = CreateHost(root, ("LogFile:FlushIntervalSeconds", "3600"));
        host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("probe").LogInformation("flush-before-dispose");
        Flush(host);
        Assert.Contains(ReadOwnLines(root), line => line.Contains("flush-before-dispose", StringComparison.Ordinal));
    }


    [Fact]
    public void Configure_callback_receives_events_with_default_enrichers()
    {
        var sink = new RecordingSink();
        var root = NewRoot();
        using var host = WorkerHostBuilder.Create(
            [],
            contentRoot: root,
            environmentName: "Production",
            operatingSystemIntegration: false,
            configureHost: builder => builder.AddWorkerSerilog(cfg => cfg.WriteTo.Sink(sink))).Build();

        host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("probe").LogInformation("callback-marker {Item}", 42);
        Flush(host);
        host.Dispose();

        var logEvent = Assert.Single(sink.Events, e => e.RenderMessage().Contains("callback-marker", StringComparison.Ordinal));
        Assert.True(logEvent.Properties.ContainsKey("Application"));
        Assert.True(logEvent.Properties.TryGetValue("Instance", out var instanceProp));
        Assert.Equal("default", ((ScalarValue)instanceProp).Value);
        Assert.Contains(ReadOwnLines(root), line => line.Contains("callback-marker", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Service_provider_callback_resolves_registered_sink()
    {
        var sink = new RecordingSink();
        RecordingSink? resolved = null;
        await using var tester = WorkerAppTester.Create<SerilogLoggingTests>()
            .ConfigureApp(app =>
            {
                app.ConfigureHost(builder => builder.Services.AddSingleton(sink));
                app.AddWorkerSerilog((services, cfg) =>
                {
                    resolved = services.GetRequiredService<RecordingSink>();
                    cfg.WriteTo.Sink(resolved);
                });
                app.Commands.Add<MarkerCommand>();
            })
            .Build();

        var result = await tester.RunCommandAsync("marker");
        Assert.Equal(0, result.ExitCode);

        Assert.Same(sink, resolved);
        var logEvent = Assert.Single(sink.Events, e => e.RenderMessage().Contains("stderr-log-marker", StringComparison.Ordinal));
        Assert.True(logEvent.Properties.ContainsKey("Application"));
        Assert.True(logEvent.Properties.ContainsKey("Instance"));
    }

    [Fact]
    public async Task Callback_preserves_standard_error_routing_and_opentelemetry_export()
    {
        var sink = new RecordingSink();
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var previousOut = Console.Out;
        var previousErr = Console.Error;
        Console.SetOut(stdout);
        Console.SetError(stderr);
        try
        {
            await using var tester = WorkerAppTester.Create<SerilogLoggingTests>()
                .ConfigureApp(app =>
                {
                    app.AddWorkerSerilog(cfg => cfg.WriteTo.Sink(sink));
                    app.Commands.Add<MarkerCommand>();
                })
                .Build();
            var result = await tester.RunCommandAsync("marker");
            Assert.Equal(0, result.ExitCode);
            Assert.Contains("command-output-marker", result.StandardOutput, StringComparison.Ordinal);
            Assert.DoesNotContain("stderr-log-marker", result.StandardOutput, StringComparison.Ordinal);
            Assert.DoesNotContain("stderr-log-marker", stdout.ToString(), StringComparison.Ordinal);
            Assert.Contains("stderr-log-marker", stderr.ToString(), StringComparison.Ordinal);
            Assert.Contains(sink.Events, e => e.RenderMessage().Contains("stderr-log-marker", StringComparison.Ordinal));
        }
        finally
        {
            Console.SetOut(previousOut);
            Console.SetError(previousErr);
        }

        var bodies = new List<byte[]>();
        using var listener = StartCollector(bodies);
        var endpoint = listener.Prefixes.Single().TrimEnd('/');
        var root = NewRoot();
        var otelSink = new RecordingSink();
        using var host = WorkerHostBuilder.Create(
            [],
            contentRoot: root,
            environmentName: "Production",
            operatingSystemIntegration: false,
            enableTelemetry: true,
            configureHost: builder =>
            {
                builder.Configuration.AddInMemoryCollection(
                [
                    new KeyValuePair<string, string?>("OTEL_EXPORTER_OTLP_ENDPOINT", endpoint),
                    new KeyValuePair<string, string?>("OTEL_EXPORTER_OTLP_PROTOCOL", "http/protobuf"),
                    new KeyValuePair<string, string?>("Logging:LogLevel:Default", "Information"),
                ]);
                builder.AddWorkerSerilog(cfg => cfg.WriteTo.Sink(otelSink));
            }).Build();

        const string marker = "otlp-callback-marker-9b2e";
        host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("probe").LogInformation(marker);
        Flush(host);
        TelemetryShutdown.EnsureStarted(host.Services);
        TelemetryShutdown.Flush(host.Services);
        host.Dispose();

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && CountRequestsContaining(bodies, marker) == 0)
        {
            await Task.Delay(50);
        }

        Assert.Equal(1, CountRequestsContaining(bodies, marker));
        Assert.Single(otelSink.Events, e => e.RenderMessage().Contains(marker, StringComparison.Ordinal));
    }

    [Fact]
    public void Repeated_AddWorkerSerilog_calls_are_idempotent_and_run_callbacks_in_order()
    {
        var order = new List<string>();
        var sinkA = new RecordingSink();
        var sinkB = new RecordingSink();
        var root = NewRoot();
        using var host = WorkerHostBuilder.Create(
            [],
            contentRoot: root,
            environmentName: "Production",
            operatingSystemIntegration: false,
            configureHost: builder =>
            {
                builder.AddWorkerSerilog();
                builder.AddWorkerSerilog((Action<global::Serilog.LoggerConfiguration>?)null);
                builder.AddWorkerSerilog((Action<IServiceProvider, global::Serilog.LoggerConfiguration>?)null);
                builder.AddWorkerSerilog(cfg =>
                {
                    order.Add("first");
                    cfg.WriteTo.Sink(sinkA);
                });
                builder.AddWorkerSerilog((_, cfg) =>
                {
                    order.Add("second");
                    cfg.WriteTo.Sink(sinkB);
                });
            }).Build();

        host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("probe").LogInformation("idempotent-callback-marker");
        Flush(host);
        host.Dispose();

        Assert.Equal(["first", "second"], order);
        Assert.Single(sinkA.Events, e => e.RenderMessage().Contains("idempotent-callback-marker", StringComparison.Ordinal));
        Assert.Single(sinkB.Events, e => e.RenderMessage().Contains("idempotent-callback-marker", StringComparison.Ordinal));
        Assert.Equal(1, ReadOwnLines(root).Count(line => line.Contains("idempotent-callback-marker", StringComparison.Ordinal)));
    }

    private static async Task AssertConsoleGoesToStandardError(bool configureSerilogSection)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var previousOut = Console.Out;
        var previousErr = Console.Error;
        Console.SetOut(stdout);
        Console.SetError(stderr);
        try
        {
            var builder = WorkerAppTester.Create<SerilogLoggingTests>()
                .ConfigureApp(app =>
                {
                    app.AddWorkerSerilog();
                    app.Commands.Add<MarkerCommand>();
                });
            if (configureSerilogSection)
            {
                builder.UseSetting("Serilog:Using:0", "Serilog.Sinks.Console");
                builder.UseSetting("Serilog:MinimumLevel:Default", "Information");
                builder.UseSetting("Serilog:WriteTo:0:Name", "Console");
            }

            await using var tester = builder.Build();
            var result = await tester.RunCommandAsync("marker");
            Assert.Equal(0, result.ExitCode);
            Assert.Contains("command-output-marker", result.StandardOutput, StringComparison.Ordinal);
            Assert.DoesNotContain("stderr-log-marker", result.StandardOutput, StringComparison.Ordinal);
            Assert.DoesNotContain("stderr-log-marker", stdout.ToString(), StringComparison.Ordinal);
            Assert.Contains("stderr-log-marker", stderr.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Console.SetOut(previousOut);
            Console.SetError(previousErr);
        }
    }


    [Fact]
    public async Task Console_log_control_suppresses_serilog_console_sink_and_keeps_file_sink_writing()
    {
        var root = NewRoot();
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var previousOut = Console.Out;
        var previousErr = Console.Error;
        Console.SetOut(stdout);
        Console.SetError(stderr);
        try
        {
            using var host = CreateHost(root);
            var control = host.Services.GetRequiredService<WorkerKit.Hosting.Cli.IConsoleLogControl>();
            var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("serilog-suppress");

            logger.LogInformation("serilog-before-suppress");
            using (control.Suppress())
            {
                logger.LogInformation("serilog-during-suppress-main");
                await Task.Run(() => logger.LogInformation("serilog-during-suppress-bg"));
            }

            logger.LogInformation("serilog-after-suppress");
            Flush(host);
            host.Dispose();

            var consoleAll = stdout.ToString() + stderr.ToString();
            Assert.Contains("serilog-before-suppress", consoleAll, StringComparison.Ordinal);
            Assert.Contains("serilog-after-suppress", consoleAll, StringComparison.Ordinal);
            Assert.DoesNotContain("serilog-during-suppress-main", consoleAll, StringComparison.Ordinal);
            Assert.DoesNotContain("serilog-during-suppress-bg", consoleAll, StringComparison.Ordinal);

            var fileText = string.Join('\n', ReadOwnLines(root));
            Assert.Contains("serilog-before-suppress", fileText, StringComparison.Ordinal);
            Assert.Contains("serilog-during-suppress-main", fileText, StringComparison.Ordinal);
            Assert.Contains("serilog-during-suppress-bg", fileText, StringComparison.Ordinal);
            Assert.Contains("serilog-after-suppress", fileText, StringComparison.Ordinal);
        }
        finally
        {
            Console.SetOut(previousOut);
            Console.SetError(previousErr);
        }
    }

    [Fact]
    public async Task Command_SuppressConsoleLogging_suppresses_serilog_console_sink_and_keeps_file_sink_writing()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var previousOut = Console.Out;
        var previousErr = Console.Error;
        Console.SetOut(stdout);
        Console.SetError(stderr);
        try
        {
            await using var tester = WorkerAppTester.Create<SerilogLoggingTests>()
                .ConfigureApp(app =>
                {
                    app.AddWorkerSerilog();
                    app.Commands.Add<SilentSerilogCommand>();
                })
                .Build();

            var result = await tester.RunCommandAsync("silent-serilog");
            Assert.Equal(0, result.ExitCode);
            Assert.Contains("silent-serilog-output", result.StandardOutput, StringComparison.Ordinal);
            Assert.DoesNotContain("silent-serilog-log-marker", stdout.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("silent-serilog-log-marker", stderr.ToString(), StringComparison.Ordinal);

            var fileText = string.Join('\n', ReadOwnLines(tester.InstanceDirectory));
            Assert.Contains("silent-serilog-log-marker", fileText, StringComparison.Ordinal);
        }
        finally
        {
            Console.SetOut(previousOut);
            Console.SetError(previousErr);
        }
    }

    private sealed class SilentSerilogCommand(
        ILogger<SilentSerilogCommand> logger,
        ICommandOutput output,
        WorkerKit.Hosting.Cli.IConsoleLogControl consoleLogControl) : IWorkerCommand
    {
        public static CommandSpec Spec { get; } = new("silent-serilog", "Serilog command with SuppressConsoleLogging.");

        static bool IWorkerCommand.ValidateOptions => false;

        static bool IWorkerCommand.SuppressConsoleLogging => true;

        public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
        {
            Assert.True(consoleLogControl.IsSuppressed);
            logger.LogInformation("silent-serilog-log-marker");
            output.WriteLine("silent-serilog-output");
            return Task.FromResult(0);
        }
    }

    private static IHost CreateHost(string root, params (string Key, string Value)[] settings)
    {
        return WorkerHostBuilder.Create(
            [],
            contentRoot: root,
            environmentName: "Production",
            operatingSystemIntegration: false,
            configureHost: builder =>
            {
                if (settings.Length > 0)
                {
                    builder.Configuration.AddInMemoryCollection(
                        settings.Select(setting => new KeyValuePair<string, string?>(setting.Key, setting.Value)));
                }

                builder.AddWorkerSerilog();
            }).Build();
    }

    private static void Flush(IHost host)
    {
        foreach (var flusher in host.Services.GetServices<ILogFlusher>())
        {
            flusher.Flush();
        }
    }

    private static List<string> ReadOwnLines(string root)
    {
        var logs = Path.Combine(root, "logs");
        if (!Directory.Exists(logs))
        {
            return [];
        }

        var lines = new List<string>();
        foreach (var file in Directory.EnumerateFiles(logs, "worker-*.json").OrderBy(path => path, StringComparer.Ordinal))
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
            {
                if (line.Length > 0)
                {
                    lines.Add(line);
                }
            }
        }

        return lines;
    }

    private static string NewRoot() => Directory.CreateTempSubdirectory("wk-serilog").FullName;

    private static HttpListener StartCollector(List<byte[]> bodies)
    {
        var port = GetFreePort();
        var listener = new HttpListener();
        listener.Prefixes.Add("http://127.0.0.1:" + port + "/");
        listener.Start();
        _ = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                HttpListenerContext context;
                try
                {
                    context = await listener.GetContextAsync();
                }
                catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException or InvalidOperationException)
                {
                    return;
                }

                using var buffer = new MemoryStream();
                await context.Request.InputStream.CopyToAsync(buffer);
                lock (bodies)
                {
                    bodies.Add(buffer.ToArray());
                }

                context.Response.StatusCode = 200;
                context.Response.Close();
            }
        });
        return listener;
    }

    private static int CountRequestsContaining(List<byte[]> bodies, string marker)
    {
        var needle = Encoding.UTF8.GetBytes(marker);
        var count = 0;
        lock (bodies)
        {
            foreach (var body in bodies)
            {
                if (CountSequence(body, needle) > 0)
                {
                    count++;
                }
            }
        }

        return count;
    }

    private static int CountSequence(byte[] haystack, byte[] needle)
    {
        var count = 0;
        for (var index = 0; index <= haystack.Length - needle.Length; index++)
        {
            var matched = true;
            for (var offset = 0; offset < needle.Length; offset++)
            {
                if (haystack[index + offset] != needle[offset])
                {
                    matched = false;
                    break;
                }
            }

            if (matched)
            {
                count++;
                index += needle.Length - 1;
            }
        }

        return count;
    }

    private static int GetFreePort()
    {
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static async Task<string> Text(ResourceSession session, string uri)
    {
        var result = await session.Client.ReadResourceAsync(uri);
        return ((TextResourceContents)result.Contents[0]).Text;
    }


    private sealed class RecordingSink : ILogEventSink
    {
        private readonly object _gate = new();
        private readonly List<LogEvent> _events = [];

        public IReadOnlyList<LogEvent> Events
        {
            get
            {
                lock (_gate)
                {
                    return [.. _events];
                }
            }
        }

        public void Emit(LogEvent logEvent)
        {
            lock (_gate)
            {
                _events.Add(logEvent);
            }
        }
    }

    private sealed class MarkerCommand : IWorkerCommand
    {
        private readonly ILogger _logger;
        private readonly ICommandOutput _output;

        public MarkerCommand(ILogger<MarkerCommand> logger, ICommandOutput output)
        {
            _logger = logger;
            _output = output;
        }

        public static CommandSpec Spec { get; } = new("marker", "Log one line.");

        static bool IWorkerCommand.ValidateOptions => false;

        public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
        {
            _logger.LogInformation("stderr-log-marker");
            _output.WriteLine("command-output-marker");
            return Task.FromResult(0);
        }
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

        public static async Task<ResourceSession> Start(Action<WorkerAppBuilder> configure)
        {
            var tester = WorkerAppTester.Create<SerilogLoggingTests>().ConfigureApp(configure).Build();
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
