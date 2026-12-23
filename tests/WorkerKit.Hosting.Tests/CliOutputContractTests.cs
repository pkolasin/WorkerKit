using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WorkerKit.Abstractions.Commands;
using WorkerKit.Hosting.Cli;
using WorkerKit.Hosting.Configuration;
using WorkerKit.Hosting.Security;
using WorkerKit.Abstractions.Security;
using WorkerKit.Testing;

namespace WorkerKit.Hosting.Tests;

public sealed class SecretKeyRulesTests
{
    [Theory]
    [InlineData("Data:ConnectionString")]
    [InlineData("Mqtt:Password")]
    [InlineData("Sms:AuthToken")]
    [InlineData("Mqtt:DeviceSecret")]
    [InlineData("Client:ApiKey")]
    [InlineData("Client:AccessKey")]
    [InlineData("Signing:PrivateKey")]
    [InlineData("Auth:Credential")]
    [InlineData("Http:Authorization")]
    [InlineData("Gateway:SubscriptionKey")]
    [InlineData("Key")]
    [InlineData("Storage:AccountKey")]
    [InlineData("License:LicenseKey")]
    [InlineData("Auth:SharedKey")]
    public void Secret_names_match(string key)
    {
        Assert.True(SecretKeyRules.IsSecret(key));
        Assert.True(OptionsSectionCatalog.IsSecret(key));
    }

    [Theory]
    [InlineData("Queue:PartitionKey")]
    [InlineData("Row:PrimaryKey")]
    [InlineData("Link:ForeignKey")]
    [InlineData("Cache:CacheKey")]
    [InlineData("Http:AuthorizationUrl")]
    [InlineData("Keyboard")]
    [InlineData("Worker:Name")]
    [InlineData("OpenMeteo:BaseAddress")]
    [InlineData("Animal:Monkey")]
    public void Identifier_names_are_not_secret(string key)
    {
        Assert.False(SecretKeyRules.IsSecret(key));
        Assert.False(OptionsSectionCatalog.IsSecret(key));
    }

    [Fact]
    public void Mark_secret_opts_in_without_a_matching_name()
    {
        var catalog = new OptionsSectionCatalog();
        catalog.MarkSecret("Custom:Pin");

        Assert.False(OptionsSectionCatalog.IsSecret("Custom:Pin"));
        Assert.True(catalog.IsSecretKey("Custom:Pin"));
        Assert.False(catalog.IsSecretKey("Custom:Name"));
    }
}

public sealed class RedactorTests
{
    [Fact]
    public void Redactor_masks_fields_and_removes_secret_values()
    {
        var catalog = new OptionsSectionCatalog();
        catalog.MarkSecret("Custom:Pin");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Data:ConnectionString"] = "Server=secret-value",
            ["Client:ApiKey"] = "live-key-value",
            ["Custom:Pin"] = "pin-value-9",
            ["Worker:Name"] = "visible",
        }).Build();
        var redactor = new ConfigurationRedactor(configuration, catalog);

        Assert.Equal("Se****ue", redactor.Mask(configuration["Data:ConnectionString"]));
        Assert.Equal("****", redactor.Mask("abcd"));
        Assert.Equal("(empty)", redactor.Mask(""));
        Assert.DoesNotContain("secret-value", redactor.Redact("boom Server=secret-value"), StringComparison.Ordinal);
        Assert.DoesNotContain("live-key-value", redactor.Redact("key live-key-value"), StringComparison.Ordinal);
        Assert.DoesNotContain("pin-value-9", redactor.Redact("pin pin-value-9"), StringComparison.Ordinal);
        Assert.Contains("visible", redactor.Redact("name visible"), StringComparison.Ordinal);
        Assert.Contains("****", redactor.Redact("boom Server=secret-value"), StringComparison.Ordinal);

        redactor.MarkValue("extra-secret");
        Assert.DoesNotContain("extra-secret", redactor.Redact("saw extra-secret"), StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => redactor.MarkValue("ab"));
    }

    [Fact]
    public void Redactor_replaces_a_json_escaped_secret()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Client:ApiKey"] = "a\"b\\c",
        }).Build();
        var redactor = new ConfigurationRedactor(configuration, new OptionsSectionCatalog());
        var json = JsonSerializer.Serialize(new Dictionary<string, string> { ["note"] = "a\"b\\c" });

        var redacted = redactor.Redact(json);

        Assert.DoesNotContain("a\\\"b\\\\c", redacted, StringComparison.Ordinal);
        Assert.Contains("****", redacted, StringComparison.Ordinal);
    }
}

public sealed class CommandOutputScopeTests
{
    [Fact]
    public async Task Concurrent_scopes_do_not_share_lines()
    {
        var router = new RoutingCommandOutput(new RecordingOutput());
        var first = new RecordingOutput();
        var second = new RecordingOutput();

        await Task.WhenAll(Write(router, first, "one"), Write(router, second, "two"));

        Assert.Equal("one", Assert.Single(first.Lines));
        Assert.Equal("two", Assert.Single(second.Lines));
    }

    private static async Task Write(RoutingCommandOutput router, RecordingOutput target, string line)
    {
        using (CommandOutputScope.Begin(target))
        {
            await Task.Yield();
            router.WriteLine(line);
            router.WriteError(line + "-err");
        }
    }
}

public sealed class CommandJsonTests
{
    [Fact]
    public async Task Version_json_is_one_success_envelope()
    {
        await using var tester = WorkerAppTester.Create<CommandJsonTests>().Build();

        var plain = await tester.RunCommandAsync("version");
        var json = await tester.RunCommandAsync("version", "--json");
        var document = json.ReadJson();
        var text = plain.StandardOutput.Trim();

        Assert.Equal(ExitCodes.Success, json.ExitCode);
        Assert.True(document.Ok);
        Assert.Equal(
            text,
            document.Data.GetProperty("name").GetString() + " " + document.Data.GetProperty("version").GetString());
    }

    [Fact]
    public async Task Check_config_json_masks_secrets_and_invalid_config_is_an_error_envelope()
    {
        const string connectionString = "Server=secret-value";
        await using var tester = WorkerAppTester.Create<CommandJsonTests>()
            .UseSetting("Data:ConnectionString", connectionString)
            .UseSetting("Client:ApiKey", "live-key-value")
            .Build();

        var json = await tester.RunCommandAsync("check-config", "--json");
        var document = json.ReadJson();

        Assert.Equal(ExitCodes.Success, json.ExitCode);
        Assert.True(document.Ok);
        var settings = document.Data.GetProperty("settings");
        Assert.Contains("****", settings.GetProperty("Data:ConnectionString").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain(connectionString, json.StandardOutput, StringComparison.Ordinal);
        Assert.DoesNotContain("live-key-value", json.StandardOutput, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(document.Data.GetProperty("telemetryService").GetString()));

        await using var named = WorkerAppTester.Create<CommandJsonTests>()
            .UseSetting("OTEL_SERVICE_NAME", " ")
            .UseSetting("OTEL_RESOURCE_ATTRIBUTES", "service.name=FromAttributes")
            .UseSetting("Telemetry:ServiceName", "FromFile")
            .Build();
        var namedJson = await named.RunCommandAsync("check-config", "--json");
        Assert.Equal(ExitCodes.Success, namedJson.ExitCode);
        Assert.Equal("FromAttributes", namedJson.ReadJson().Data.GetProperty("telemetryService").GetString());

        await using var invalid = WorkerAppTester.Create<CommandJsonTests>()
            .UseSetting("Health:PublisherPeriodSeconds", "0")
            .Build();
        var failed = await invalid.RunCommandAsync("check-config", "--json");
        var error = failed.ReadJson();

        Assert.Equal(ExitCodes.Error, failed.ExitCode);
        Assert.False(error.Ok);
        Assert.Equal(CommandErrorCodes.InvalidConfiguration, error.ErrorCode);
        Assert.Contains("Configuration is invalid", error.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Json_exception_message_is_redacted_and_help_json_returns_the_text()
    {
        await using var tester = WorkerAppTester.Create<CommandJsonTests>()
            .ConfigureApp(app => app.Commands.Add<BoomCommand>())
            .UseSetting("Custom:ApiKey", BoomCommand.Secret)
            .Build();

        var failed = await tester.RunCommandAsync("boom", "--json");
        var error = failed.ReadJson();

        Assert.Equal(ExitCodes.Error, failed.ExitCode);
        Assert.False(error.Ok);
        Assert.Equal(CommandErrorCodes.CommandFailed, error.ErrorCode);
        Assert.DoesNotContain(BoomCommand.Secret, failed.StandardOutput, StringComparison.Ordinal);
        Assert.Contains("****", error.ErrorMessage, StringComparison.Ordinal);

        var help = await tester.RunCommandAsync("help", "--json");
        var document = help.ReadJson();

        Assert.Equal(ExitCodes.Success, help.ExitCode);
        Assert.True(document.Ok);
        Assert.Contains("boom", document.Data.GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ReadJson_rejects_plain_text()
    {
        var capture = new CommandCapture(0, "not json", "");

        var exception = Assert.Throws<WorkerKitAssertException>(() => capture.ReadJson());

        Assert.Contains("JSON envelope", exception.Message, StringComparison.Ordinal);
    }

    private sealed class BoomCommand : IWorkerCommand
    {
        public const string Secret = "boom-secret-value";

        private readonly IConfiguration _configuration;

        public BoomCommand(IConfiguration configuration)
        {
            _configuration = configuration;
        }

        public static CommandSpec Spec { get; } = new("boom", "Throw with a secret in the message.");

        static bool IWorkerCommand.ValidateOptions => false;

        public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
        {
            throw new InvalidOperationException("failed " + _configuration["Custom:ApiKey"]);
        }
    }
}

public sealed class ConsoleLogRoutingTests
{
    [Fact]
    public void Run_style_host_logs_to_standard_output()
    {
        var (stdout, stderr) = CaptureHostLogs();

        Assert.Contains("stdout-log-marker", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("stdout-log-marker", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Configured_console_sink_stays_off_standard_output_for_a_connector_command()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        var existed = File.Exists(path);
        var previous = existed ? File.ReadAllText(path) : null;
        File.WriteAllText(
            path,
            """
            {
              "Serilog": {
                "Using": [ "Serilog.Sinks.Console" ],
                "MinimumLevel": { "Default": "Information" },
                "WriteTo": [ { "Name": "Console" } ]
              }
            }
            """);
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var previousOut = Console.Out;
        var previousErr = Console.Error;
        Console.SetOut(stdout);
        Console.SetError(stderr);
        try
        {
            await using var tester = WorkerAppTester.Create<ConsoleLogRoutingTests>()
                .ConfigureApp(app => app.Commands.Add<MarkerCommand>())
                .Build();
            var result = await tester.RunCommandAsync("marker");

            Assert.Equal(ExitCodes.Success, result.ExitCode);
            Assert.Contains("command-output-marker", result.StandardOutput, StringComparison.Ordinal);
            Assert.DoesNotContain("stderr-log-marker", result.StandardOutput, StringComparison.Ordinal);
            Assert.DoesNotContain("stderr-log-marker", stdout.ToString(), StringComparison.Ordinal);
            Assert.Contains("stderr-log-marker", stderr.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Console.SetOut(previousOut);
            Console.SetError(previousErr);
            if (existed)
            {
                File.WriteAllText(path, previous ?? "");
            }
            else if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public async Task Connector_command_keeps_logs_off_standard_output()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var previousOut = Console.Out;
        var previousErr = Console.Error;
        Console.SetOut(stdout);
        Console.SetError(stderr);
        try
        {
            await using var tester = WorkerAppTester.Create<ConsoleLogRoutingTests>()
                .ConfigureApp(app => app.Commands.Add<MarkerCommand>())
                .Build();
            var result = await tester.RunCommandAsync("marker");

            Assert.Equal(ExitCodes.Success, result.ExitCode);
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

    private static (string Stdout, string Stderr) CaptureHostLogs()
    {
        var root = Directory.CreateTempSubdirectory("wk-log-target").FullName;
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var previousOut = Console.Out;
        var previousErr = Console.Error;
        Console.SetOut(stdout);
        Console.SetError(stderr);
        try
        {
            using var host = WorkerHostBuilder.Create(
                [],
                contentRoot: root,
                environmentName: "Production",
                operatingSystemIntegration: false).Build();
            host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("probe").LogInformation("stdout-log-marker");
            host.Dispose();
        }
        finally
        {
            Console.SetOut(previousOut);
            Console.SetError(previousErr);
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return (stdout.ToString(), stderr.ToString());
    }


    [Fact]
    public async Task Console_log_control_suppresses_mel_console_across_threads_and_keeps_file_logging_active()
    {
        var root = Directory.CreateTempSubdirectory("wk-log-suppress").FullName;
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var previousOut = Console.Out;
        var previousErr = Console.Error;
        Console.SetOut(stdout);
        Console.SetError(stderr);
        try
        {
            using (var host = WorkerHostBuilder.Create(
                [],
                contentRoot: root,
                environmentName: "Production",
                operatingSystemIntegration: false).Build())
            {
                var control = host.Services.GetRequiredService<IConsoleLogControl>();
                var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("suppress-probe");

                Assert.False(control.IsSuppressed);
                logger.LogInformation("before-suppress-marker");

                var outer = control.Suppress();
                var inner = control.Suppress();
                Assert.True(control.IsSuppressed);

                logger.LogInformation("during-suppress-main-marker");
                await Task.Run(() => logger.LogInformation("during-suppress-bg-marker"));

                // Double-dispose of inner scope must be idempotent and keep outer suppression active.
                inner.Dispose();
                inner.Dispose();
                Assert.True(control.IsSuppressed);
                logger.LogInformation("during-suppress-outer-marker");

                // Double-dispose of outer scope must restore console logging without underflow.
                outer.Dispose();
                outer.Dispose();
                Assert.False(control.IsSuppressed);

                // Subsequent Suppress() must still work cleanly after double-dispose.
                using (control.Suppress())
                {
                    Assert.True(control.IsSuppressed);
                }

                Assert.False(control.IsSuppressed);
                logger.LogInformation("after-suppress-marker");

                foreach (var flusher in host.Services.GetServices<WorkerKit.Hosting.Logging.ILogFlusher>())
                {
                    flusher.Flush();
                }
            }

            var consoleAll = stdout.ToString() + stderr.ToString();
            Assert.Contains("before-suppress-marker", consoleAll, StringComparison.Ordinal);
            Assert.Contains("after-suppress-marker", consoleAll, StringComparison.Ordinal);
            Assert.DoesNotContain("during-suppress-main-marker", consoleAll, StringComparison.Ordinal);
            Assert.DoesNotContain("during-suppress-bg-marker", consoleAll, StringComparison.Ordinal);
            Assert.DoesNotContain("during-suppress-outer-marker", consoleAll, StringComparison.Ordinal);

            var fileText = ReadLogFiles(root);
            Assert.Contains("before-suppress-marker", fileText, StringComparison.Ordinal);
            Assert.Contains("during-suppress-main-marker", fileText, StringComparison.Ordinal);
            Assert.Contains("during-suppress-bg-marker", fileText, StringComparison.Ordinal);
            Assert.Contains("during-suppress-outer-marker", fileText, StringComparison.Ordinal);
            Assert.Contains("after-suppress-marker", fileText, StringComparison.Ordinal);
        }
        finally
        {
            Console.SetOut(previousOut);
            Console.SetError(previousErr);
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    [Fact]
    public async Task Command_SuppressConsoleLogging_suppresses_console_and_keeps_file_logging_active()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var previousOut = Console.Out;
        var previousErr = Console.Error;
        Console.SetOut(stdout);
        Console.SetError(stderr);
        try
        {
            await using var tester = WorkerAppTester.Create<ConsoleLogRoutingTests>()
                .ConfigureApp(app => app.Commands.Add<SilentConsoleCommand>())
                .Build();
            var result = await tester.RunCommandAsync("silent-console");

            Assert.Equal(ExitCodes.Success, result.ExitCode);
            Assert.Contains("silent-command-output", result.StandardOutput, StringComparison.Ordinal);
            Assert.DoesNotContain("silent-console-log-marker", stdout.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("silent-console-log-marker", stderr.ToString(), StringComparison.Ordinal);
            Assert.Contains("silent-console-log-marker", ReadLogFiles(tester.InstanceDirectory), StringComparison.Ordinal);
        }
        finally
        {
            Console.SetOut(previousOut);
            Console.SetError(previousErr);
        }
    }

    private static string ReadLogFiles(string root)
    {
        var logsDir = Path.Combine(root, "logs");
        if (!Directory.Exists(logsDir))
        {
            return string.Empty;
        }

        return string.Join(
            '\n',
            Directory.EnumerateFiles(logsDir, "worker-*.json").Select(File.ReadAllText));
    }

    private sealed class SilentConsoleCommand(
        ILogger<SilentConsoleCommand> logger,
        ICommandOutput output,
        IConsoleLogControl consoleLogControl) : IWorkerCommand
    {
        public static CommandSpec Spec { get; } = new("silent-console", "Command with SuppressConsoleLogging enabled.");

        static bool IWorkerCommand.ValidateOptions => false;

        static bool IWorkerCommand.SuppressConsoleLogging => true;

        public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
        {
            Assert.True(consoleLogControl.IsSuppressed);
            logger.LogInformation("silent-console-log-marker");
            output.WriteLine("silent-command-output");
            return Task.FromResult(ExitCodes.Success);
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

        public static CommandSpec Spec { get; } = new("marker", "Write one line and one log.");

        static bool IWorkerCommand.ValidateOptions => false;

        public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
        {
            _logger.LogInformation("stderr-log-marker");
            _output.WriteLine("command-output-marker");
            return Task.FromResult(ExitCodes.Success);
        }
    }
}
