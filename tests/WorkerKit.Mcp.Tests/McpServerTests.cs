using System.IO.Pipelines;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using WorkerKit.Abstractions.Commands;
using WorkerKit.Hosting;
using WorkerKit.Hosting.Cli;
using WorkerKit.Testing;

namespace WorkerKit.Mcp.Tests;

public sealed class McpServerTests
{
    [Fact]
    public async Task Listed_tools_keep_hyphens_hide_unmarked_commands_and_set_every_annotation()
    {
        await using var session = await Session.Start(app =>
        {
            app.Commands.Add<CheckVatStyleCommand>();
            app.Commands.Add<HiddenCommand>();
            app.Commands.AddGroup("registry", "Registry commands.", group => group.Add<ProbeCommand>());
            app.Commands.AddMcp();
        });

        var names = session.Tools.Select(tool => tool.Name).ToArray();
        Assert.Contains("check-vat", names);
        Assert.Contains("registry_probe", names);
        Assert.Contains("version", names);
        Assert.Contains("check-config", names);
        Assert.DoesNotContain("hidden", names);
        Assert.DoesNotContain("run", names);
        Assert.DoesNotContain("help", names);
        Assert.DoesNotContain("serve", names);
        Assert.DoesNotContain(names, name => name.Contains(' ', StringComparison.Ordinal));

        var checkVat = session.Tools.Single(tool => tool.Name == "check-vat");
        Assert.Equal("Check one number.", checkVat.Description);
        Assert.True(checkVat.ProtocolTool.Annotations!.ReadOnlyHint);
        Assert.False(checkVat.ProtocolTool.Annotations.DestructiveHint);
        Assert.False(checkVat.ProtocolTool.Annotations.IdempotentHint);
        Assert.True(checkVat.ProtocolTool.Annotations.OpenWorldHint);
        Assert.Equal(JsonValueKind.Object, checkVat.ProtocolTool.InputSchema.ValueKind);
        Assert.Equal("object", checkVat.ProtocolTool.InputSchema.GetProperty("type").GetString());

        var serve = session.Tester.Commands.Catalog.Find("mcp", "serve");
        Assert.NotNull(serve);
        Assert.True(serve.EnableTelemetry);
        Assert.False(serve.Spec.AgentVisible);
    }

    [Fact]
    public async Task Read_only_is_the_default_and_config_can_raise_or_lower_the_ceiling()
    {
        await using var blocked = await Session.Start(app =>
        {
            app.Commands.Add<MutateCommand>();
            app.Commands.Add<PurgeCommand>();
            app.Commands.AddMcp();
        });
        Assert.DoesNotContain(blocked.Tools, tool => tool.Name is "mutate" or "purge");

        await using var mutating = await Session.Start(
            app =>
            {
                app.Commands.Add<MutateCommand>();
                app.Commands.Add<PurgeCommand>();
                app.Commands.AddMcp();
            },
            settings: new Dictionary<string, string?> { ["Mcp:AllowedRisk"] = "Mutating" });
        Assert.Contains(mutating.Tools, tool => tool.Name == "mutate");
        Assert.DoesNotContain(mutating.Tools, tool => tool.Name == "purge");
        var mutate = mutating.Tools.Single(tool => tool.Name == "mutate");
        Assert.False(mutate.ProtocolTool.Annotations!.ReadOnlyHint);
        Assert.False(mutate.ProtocolTool.Annotations.DestructiveHint);
        Assert.True(mutate.ProtocolTool.Annotations.IdempotentHint);
        Assert.False(mutate.ProtocolTool.Annotations.OpenWorldHint);

        await using var lowered = await Session.Start(
            app =>
            {
                app.Commands.Add<MutateCommand>();
                app.Commands.AddMcp(mcp => mcp.AllowedRisk = CommandRisk.Destructive);
            },
            settings: new Dictionary<string, string?> { ["Mcp:AllowedRisk"] = "ReadOnly" });
        Assert.DoesNotContain(lowered.Tools, tool => tool.Name == "mutate");
    }

    [Fact]
    public async Task Destructive_tools_require_confirm_and_map_dry_run()
    {
        await using var session = await Session.Start(app =>
        {
            app.Commands.Add<PurgeCommand>();
            app.Commands.AddMcp(mcp => mcp.AllowedRisk = CommandRisk.Destructive);
        });

        var purge = session.Tools.Single(tool => tool.Name == "purge");
        Assert.True(purge.ProtocolTool.Annotations!.DestructiveHint);
        Assert.False(purge.ProtocolTool.Annotations.ReadOnlyHint);
        var schema = purge.ProtocolTool.InputSchema;
        Assert.True(schema.GetProperty("properties").TryGetProperty("confirm", out _));
        Assert.True(schema.GetProperty("properties").TryGetProperty("dry_run", out var dryRun));
        Assert.Equal("Preview the removal.", dryRun.GetProperty("description").GetString());
        Assert.False(schema.GetProperty("properties").TryGetProperty("dry-run", out _));
        Assert.Contains("confirm", schema.GetProperty("required").EnumerateArray().Select(item => item.GetString()));

        var rejected = await session.Client.CallToolAsync("purge", new Dictionary<string, object?> { ["id"] = "row-1" });
        Assert.True(rejected.IsError);
        Assert.Contains("requires confirm", Text(rejected), StringComparison.Ordinal);
        Assert.Equal(0, session.Log.Count);

        var preview = await session.Client.CallToolAsync("purge", new Dictionary<string, object?>
        {
            ["id"] = "row-1",
            ["confirm"] = true,
            ["dry_run"] = true,
        });
        Assert.NotEqual(true, preview.IsError);
        Assert.Equal(1, session.Log.Count);
        Assert.True(session.Log.DryRun);
        Assert.Equal("row-1", session.Log.Id);
        Assert.Contains("purge", session.Logger.Messages[^1], StringComparison.Ordinal);
        Assert.Contains("Destructive", session.Logger.Messages[^1], StringComparison.Ordinal);
        Assert.Contains("success", session.Logger.Messages[^1], StringComparison.Ordinal);
        Assert.DoesNotContain(session.Logger.Messages, message => message.Contains("row-1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sensitive_parameters_are_omitted_and_rejected_when_sent()
    {
        await using var session = await Session.Start(app =>
        {
            app.Commands.Add<SecretCommand>();
            app.Commands.AddMcp();
        });

        var secret = session.Tools.Single(tool => tool.Name == "secret");
        var properties = secret.ProtocolTool.InputSchema.GetProperty("properties");
        Assert.True(properties.TryGetProperty("id", out _));
        Assert.False(properties.TryGetProperty("token", out _));

        var rejected = await session.Client.CallToolAsync("secret", new Dictionary<string, object?>
        {
            ["id"] = "row-1",
            ["token"] = "super-secret-value",
        });
        Assert.True(rejected.IsError);
        Assert.Contains("sensitive", Text(rejected), StringComparison.Ordinal);
        Assert.DoesNotContain("super-secret-value", Text(rejected), StringComparison.Ordinal);
        Assert.Equal(0, session.Log.Count);
        Assert.DoesNotContain(session.Logger.Messages, message => message.Contains("super-secret-value", StringComparison.Ordinal));

        var accepted = await session.Client.CallToolAsync("secret", new Dictionary<string, object?> { ["id"] = "row-1" });
        Assert.NotEqual(true, accepted.IsError);
        Assert.Contains("row-1", Text(accepted), StringComparison.Ordinal);
        Assert.Equal(1, session.Log.Count);
    }

    [Fact]
    public async Task Invalid_input_and_command_failure_use_the_envelope_error()
    {
        await using var session = await Session.Start(app =>
        {
            app.Commands.Add<EchoCommand>();
            app.Commands.Add<FailCommand>();
            app.Commands.AddMcp();
        });

        var invalid = await session.Client.CallToolAsync("echo", new Dictionary<string, object?>
        {
            ["name"] = "ada",
            ["count"] = "nope",
        });
        Assert.True(invalid.IsError);
        var invalidError = Error(invalid);
        Assert.Equal(CommandErrorCodes.CommandFailed, invalidError.Code);
        Assert.Contains("count", invalidError.Message, StringComparison.Ordinal);
        Assert.Equal(0, session.Log.Count);

        var failed = await session.Client.CallToolAsync("fail");
        Assert.True(failed.IsError);
        var failedError = Error(failed);
        Assert.Equal(CommandErrorCodes.CommandFailed, failedError.Code);
        Assert.Equal("boom", failedError.Message);
    }

    [Fact]
    public async Task Output_and_exceptions_are_redacted()
    {
        await using var session = await Session.Start(
            app =>
            {
                app.Commands.Add<LeakCommand>();
                app.Commands.AddMcp();
            },
            settings: new Dictionary<string, string?> { ["Demo:Password"] = "super-secret-value" });

        var leaked = await session.Client.CallToolAsync("leak");
        Assert.NotEqual(true, leaked.IsError);
        Assert.Contains("****", Text(leaked), StringComparison.Ordinal);
        Assert.DoesNotContain("super-secret-value", Text(leaked), StringComparison.Ordinal);
        Assert.DoesNotContain("super-secret-value", leaked.StructuredContent.ToString(), StringComparison.Ordinal);

        var thrown = await session.Client.CallToolAsync("leak", new Dictionary<string, object?> { ["throw"] = true });
        Assert.True(thrown.IsError);
        Assert.Contains("****", Text(thrown), StringComparison.Ordinal);
        Assert.DoesNotContain("super-secret-value", Text(thrown), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Version_returns_the_json_envelope_as_structured_content()
    {
        await using var session = await Session.Start(app => app.Commands.AddMcp());

        var result = await session.Client.CallToolAsync("version");

        Assert.NotEqual(true, result.IsError);
        var document = CommandJsonDocument.Parse(Text(result));
        Assert.True(document.Ok);
        Assert.Equal(JsonValueKind.Object, result.StructuredContent!.Value.ValueKind);
        Assert.True(result.StructuredContent.Value.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task Cli_and_json_parse_the_same_spec_into_the_same_result()
    {
        await using var session = await Session.Start(app =>
        {
            app.Commands.Add<EchoCommand>();
            app.Commands.AddMcp();
        });

        var cli = await session.Tester.RunCommandAsync(
            "echo",
            "--name", "ada",
            "--count", "3",
            "--flag",
            "--size", "9",
            "--ratio", "1.5",
            "--amount", "12.50",
            "--delay", "01:02:03",
            "--day", "2024-01-02",
            "--instant", "2024-01-02T03:04:05+00:00",
            "--kind", "alpha",
            "--tag", "one",
            "--tag", "two",
            "--file", "note.txt",
            "--directory", "tmp",
            "--json");
        Assert.Equal(0, cli.ExitCode);
        var cliData = cli.ReadJson().Data.GetRawText();

        var tool = await session.Client.CallToolAsync("echo", new Dictionary<string, object?>
        {
            ["name"] = "ada",
            ["count"] = 3,
            ["flag"] = true,
            ["size"] = 9,
            ["ratio"] = 1.5,
            ["amount"] = "12.50",
            ["delay"] = "01:02:03",
            ["day"] = "2024-01-02",
            ["instant"] = "2024-01-02T03:04:05+00:00",
            ["kind"] = "alpha",
            ["tag"] = new[] { "one", "two" },
            ["file"] = "note.txt",
            ["directory"] = "tmp",
        });

        Assert.NotEqual(true, tool.IsError);
        var toolData = CommandJsonDocument.Parse(Text(tool)).Data.GetRawText();
        Assert.Equal(cliData, toolData);
    }

    [Fact]
    public void An_undefined_risk_ceiling_is_rejected()
    {
        var commands = WorkerCommands.Create([]);
        var error = Assert.Throws<ArgumentOutOfRangeException>(() =>
            commands.AddMcp(mcp => mcp.AllowedRisk = (CommandRisk)99));
        Assert.Contains("AllowedRisk", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Failure_json_escapes_quotes_and_keeps_the_error_envelope()
    {
        await using var session = await Session.Start(app =>
        {
            app.Commands.Add<EchoCommand>();
            app.Commands.AddMcp();
        });

        var invalid = await session.Client.CallToolAsync("echo", new Dictionary<string, object?>
        {
            ["name"] = "ada",
            ["count"] = "say \"nope\"",
        });
        Assert.True(invalid.IsError);
        var text = Text(invalid);
        Assert.Contains("\"ok\":false", text, StringComparison.Ordinal);
        var error = Error(invalid);
        Assert.Equal(CommandErrorCodes.CommandFailed, error.Code);
        Assert.Contains("count", error.Message, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(text);
        Assert.False(document.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(error.Message, document.RootElement.GetProperty("error").GetProperty("message").GetString());
    }

    [Fact]
    public async Task Config_binds_allowed_risk_ignore_case_and_keeps_the_callback_when_absent()
    {
        await using var lowered = await Session.Start(
            app =>
            {
                app.Commands.Add<MutateCommand>();
                app.Commands.AddMcp(mcp => mcp.AllowedRisk = CommandRisk.Destructive);
            },
            settings: new Dictionary<string, string?> { ["Mcp:AllowedRisk"] = "mutating" });
        Assert.Contains(lowered.Tools, tool => tool.Name == "mutate");

        await using var callback = await Session.Start(app =>
        {
            app.Commands.Add<MutateCommand>();
            app.Commands.AddMcp(mcp => mcp.AllowedRisk = CommandRisk.Mutating);
        });
        Assert.Contains(callback.Tools, tool => tool.Name == "mutate");
    }

    private static string Text(CallToolResult result) => ((TextContentBlock)result.Content[0]).Text;

    private static (string Code, string Message) Error(CallToolResult result)
    {
        var document = CommandJsonDocument.Parse(Text(result));
        return (document.ErrorCode!, document.ErrorMessage!);
    }

    private sealed class Session : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop;
        private readonly Task _server;

        private Session(WorkerAppTester tester, McpClient client, Task server, CaptureLogger logger, CancellationTokenSource stop)
        {
            Tester = tester;
            Client = client;
            _server = server;
            _stop = stop;
            Logger = logger;
            Log = tester.Services.GetRequiredService<CallLog>();
            Tools = client.ListToolsAsync().GetAwaiter().GetResult();
        }

        public WorkerAppTester Tester { get; }

        public McpClient Client { get; }

        public CaptureLogger Logger { get; }

        public CallLog Log { get; }

        public IList<McpClientTool> Tools { get; }

        public static async Task<Session> Start(
            Action<WorkerAppBuilder> configure,
            IReadOnlyDictionary<string, string?>? settings = null)
        {
            var builder = WorkerAppTester.Create<McpServerTests>()
                .ConfigureApp(app =>
                {
                    app.ConfigureHost(host => host.Services.AddSingleton<CallLog>());
                    configure(app);
                });
            if (settings is not null)
            {
                builder.UseSettings(settings);
            }

            var tester = builder.Build();
            var logger = new CaptureLogger();
            var tools = McpToolCatalog.Create(
                tester.Commands.Catalog,
                tester.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<McpCommandOptions>>().Value,
                tester.Services.GetRequiredService<IServiceScopeFactory>(),
                logger);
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
                stop.Token);
            var client = await McpClient.CreateAsync(new StreamClientTransport(
                clientToServer.Writer.AsStream(),
                serverToClient.Reader.AsStream()));
            return new Session(tester, client, server, logger, stop);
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

    private sealed class CaptureLogger : ILogger
    {
        public List<string> Messages { get; } = [];

        public IDisposable BeginScope<TState>(TState state)
            where TState : notnull
            => Empty.Instance;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
        }

        private sealed class Empty : IDisposable
        {
            public static readonly Empty Instance = new();

            public void Dispose()
            {
            }
        }
    }
}
