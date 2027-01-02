using System.CommandLine;
using Microsoft.Extensions.DependencyInjection;
using WorkerKit.Abstractions.Security;
using WorkerKit.Hosting.Cli;
using WorkerKit.Testing;

namespace WorkerKit.Hosting.Tests;

public sealed class CommandAgentMetadataTests
{
    [Fact]
    public void ForAgents_opts_in_and_keeps_collection_initializer_order()
    {
        var before = new CommandOption<string>("--id", "Record id.");
        var after = new CommandOption<bool>("--verbose", "Write extra detail.");
        var spec = new CommandSpec("lookup", "Look up one record.")
        {
            before,
        }.ForAgents(CommandRisk.Mutating, idempotent: true, openWorld: true, dryRun: true);
        var chained = new CommandSpec("search", "Search records.")
        {
            after,
        }.ForAgents(CommandRisk.ReadOnly);

        Assert.True(spec.AgentVisible);
        Assert.Equal(CommandRisk.Mutating, spec.Risk);
        Assert.True(spec.Idempotent);
        Assert.True(spec.OpenWorld);
        Assert.True(spec.SupportsDryRun);
        Assert.Same(before, Assert.Single(spec.Parameters));
        Assert.Empty(spec.GetAgentMetadataErrors());

        Assert.Same(spec, spec.ForAgents(CommandRisk.Destructive));
        Assert.Equal(CommandRisk.Destructive, spec.Risk);
        Assert.False(spec.Idempotent);
        Assert.False(spec.OpenWorld);
        Assert.False(spec.SupportsDryRun);

        Assert.True(chained.AgentVisible);
        Assert.Equal(CommandRisk.ReadOnly, chained.Risk);
        Assert.False(chained.Idempotent);
        Assert.False(chained.OpenWorld);
        Assert.False(chained.SupportsDryRun);
        Assert.Same(after, Assert.Single(chained.Parameters));
        Assert.Empty(chained.GetAgentMetadataErrors());
    }

    [Fact]
    public void A_new_spec_is_hidden_and_an_undefined_risk_is_rejected()
    {
        var hidden = new CommandSpec("lookup", "Look up one record.");

        Assert.False(hidden.AgentVisible);
        Assert.Null(hidden.Risk);
        Assert.False(hidden.Idempotent);
        Assert.False(hidden.OpenWorld);
        Assert.False(hidden.SupportsDryRun);
        Assert.Empty(hidden.GetAgentMetadataErrors());

        var undefined = Assert.Throws<ArgumentOutOfRangeException>(() =>
            hidden.ForAgents((CommandRisk)99));
        Assert.Equal("risk", undefined.ParamName);
    }

    [Fact]
    public void Agent_metadata_errors_name_the_command_path()
    {
        var missing = new CommandSpec("lookup", "Look up one record.") { AgentVisible = true };
        var undefined = new CommandSpec("lookup", "Look up one record.")
        {
            AgentVisible = true,
            Risk = (CommandRisk)99,
        };
        var dryRun = new CommandSpec("lookup", "Look up one record.").ForAgents(CommandRisk.ReadOnly, dryRun: true);

        Assert.Contains("lookup", Assert.Single(missing.GetAgentMetadataErrors()), StringComparison.Ordinal);
        Assert.Contains("CommandRisk", Assert.Single(missing.GetAgentMetadataErrors()), StringComparison.Ordinal);
        Assert.Contains("not a defined value", Assert.Single(undefined.GetAgentMetadataErrors()), StringComparison.Ordinal);
        Assert.Contains(
            "registry lookup",
            Assert.Single(dryRun.GetAgentMetadataErrors("registry lookup")),
            StringComparison.Ordinal);
        Assert.Contains("SupportsDryRun", Assert.Single(dryRun.GetAgentMetadataErrors()), StringComparison.Ordinal);
    }

    [Fact]
    public void Parameter_metadata_covers_scalars_arrays_and_enums()
    {
        var spec = MetadataCommand.Spec;

        AssertParameter(spec, "--text", typeof(string), required: true, allowed: null, sensitive: true);
        AssertParameter(spec, "--flag", typeof(bool), required: false, allowed: null, sensitive: false);
        AssertParameter(spec, "--count", typeof(int), required: false, allowed: null, sensitive: false);
        AssertParameter(spec, "--size", typeof(long), required: false, allowed: null, sensitive: false);
        AssertParameter(spec, "--ratio", typeof(double), required: false, allowed: null, sensitive: false);
        AssertParameter(spec, "--amount", typeof(decimal), required: false, allowed: null, sensitive: false);
        AssertParameter(spec, "--delay", typeof(TimeSpan), required: false, allowed: null, sensitive: false);
        AssertParameter(spec, "--day", typeof(DateOnly), required: false, allowed: null, sensitive: false);
        AssertParameter(spec, "--at", typeof(DateTimeOffset), required: false, allowed: null, sensitive: false);
        AssertParameter(spec, "--file", typeof(FileInfo), required: false, allowed: null, sensitive: false);
        AssertParameter(spec, "--folder", typeof(DirectoryInfo), required: false, allowed: null, sensitive: false);
        AssertParameter(spec, "--texts", typeof(string[]), required: false, allowed: null, sensitive: true);
        AssertParameter(spec, "--flags", typeof(bool[]), required: false, allowed: null, sensitive: false);
        AssertParameter(spec, "--counts", typeof(int[]), required: false, allowed: null, sensitive: false);
        AssertParameter(spec, "--sizes", typeof(long[]), required: false, allowed: null, sensitive: false);
        AssertParameter(spec, "--ratios", typeof(double[]), required: false, allowed: null, sensitive: false);
        AssertParameter(spec, "--amounts", typeof(decimal[]), required: false, allowed: null, sensitive: false);
        AssertParameter(spec, "--delays", typeof(TimeSpan[]), required: false, allowed: null, sensitive: false);
        AssertParameter(spec, "--days", typeof(DateOnly[]), required: false, allowed: null, sensitive: false);
        AssertParameter(spec, "--ats", typeof(DateTimeOffset[]), required: false, allowed: null, sensitive: false);
        AssertParameter(spec, "--files", typeof(FileInfo[]), required: false, allowed: null, sensitive: false);
        AssertParameter(spec, "--folders", typeof(DirectoryInfo[]), required: false, allowed: null, sensitive: false);
        AssertParameter(spec, "--color", typeof(MetadataColor), required: false, allowed: ["Red", "Green", "Blue"], sensitive: false);
        AssertParameter(spec, "--colors", typeof(MetadataColor[]), required: false, allowed: ["Red", "Green", "Blue"], sensitive: false);
        AssertParameter(spec, "--mode", typeof(MetadataFlags), required: false, allowed: ["None", "Read", "Write"], sensitive: false);
        AssertParameter(spec, "label", typeof(string), required: true, allowed: null, sensitive: true);
        AssertParameter(spec, "note", typeof(string), required: false, allowed: null, sensitive: false);
        AssertParameter(spec, "shade", typeof(MetadataColor), required: true, allowed: ["Red", "Green", "Blue"], sensitive: false);
        AssertParameter(spec, "shades", typeof(MetadataColor[]), required: false, allowed: ["Red", "Green", "Blue"], sensitive: false);

        var plain = new CommandOption<MetadataColor>("--plain", "Plain enum option.");
        Assert.Equal(typeof(MetadataColor), plain.ValueType);
        Assert.False(plain.IsRequired);
        Assert.Null(plain.AllowedValues);
        Assert.False(plain.IsSensitive);
    }

    [Fact]
    public void Catalog_lists_groups_connector_commands_and_read_only_diagnostics()
    {
        var commands = WorkerCommands.Create([]);
        commands.Add<TelemetryProbe>();
        commands.AddGroup("registry", "Registry commands.", group =>
            group.AddGroup("inner", "Inner commands.", inner => inner.Add<ScopeProbeCommand>()));

        var catalog = commands.Catalog;
        var version = catalog.Find("version");
        var checkConfig = catalog.Find("check-config");
        var probe = catalog.Find("registry", "inner", "scope-probe");
        var telemetry = catalog.Find("telemetry-probe");
        var inner = Assert.Single(catalog.Groups, group => group.Name == "inner");

        Assert.NotNull(version);
        Assert.True(version.IsBuiltIn);
        Assert.True(version.Spec.AgentVisible);
        Assert.Equal(CommandRisk.ReadOnly, version.Spec.Risk);
        Assert.False(version.ValidateOptions);
        Assert.False(version.EnableTelemetry);
        Assert.Empty(version.GroupPath);
        Assert.Equal("version", version.PathText);

        Assert.NotNull(checkConfig);
        Assert.True(checkConfig.IsBuiltIn);
        Assert.Equal(CommandRisk.ReadOnly, checkConfig.Spec.Risk);
        Assert.True(checkConfig.Spec.AgentVisible);
        Assert.Null(catalog.Find("run"));
        Assert.Null(catalog.Find("help"));

        Assert.NotNull(probe);
        Assert.False(probe.IsBuiltIn);
        Assert.Equal(["registry", "inner"], probe.GroupPath);
        Assert.Equal(["registry", "inner", "scope-probe"], probe.Path);
        Assert.Equal("registry inner scope-probe", probe.PathText);
        Assert.Same(ScopeProbeCommand.Spec, probe.Spec);
        Assert.False(probe.ValidateOptions);
        Assert.False(probe.EnableTelemetry);

        Assert.NotNull(telemetry);
        Assert.True(telemetry.EnableTelemetry);
        Assert.Equal(["registry"], Assert.Single(catalog.Groups, group => group.Name == "registry").Path);
        Assert.Equal(["registry", "inner"], inner.Path);
        Assert.Equal("Inner commands.", inner.Description);
        Assert.Empty(catalog.AgentMetadataFailures());
    }

    [Fact]
    public async Task InvokeAsync_runs_the_handler_inside_the_output_scope()
    {
        ScopeProbeCommand.Reset();
        var directory = NewDirectory();
        try
        {
            var app = WorkerApp.CreateBuilder<CommandAgentMetadataTests>(["--instance-dir", directory]);
            app.UseOperatingSystemIntegration(false);
            app.Commands.Add<ScopeProbeCommand>();
            using var host = app.BuildHost(contentRoot: directory, operatingSystemIntegration: false).Build();
            await using var scope = host.Services.CreateAsyncScope();
            var output = new RecordingOutput();
            var registration = app.Commands.Catalog.Find("scope-probe");
            Assert.NotNull(registration);

            var code = await registration.InvokeAsync(
                scope,
                TestCommandArgs.With(ScopeProbeCommand.NameOption, "ada"),
                output,
                CancellationToken.None);
            var version = await app.Commands.Catalog.Find("version")!.InvokeAsync(
                scope,
                new TestCommandArgs(),
                output,
                CancellationToken.None);

            Assert.Equal(ExitCodes.Success, code);
            Assert.Equal(ExitCodes.Success, version);
            Assert.Equal("ada", ScopeProbeCommand.Seen);
            Assert.True(ScopeProbeCommand.SawOutputScope);
            Assert.Contains("ada", output.Lines);
            Assert.Contains(output.Lines, line => line.Contains("WorkerKit.Hosting.Tests", StringComparison.Ordinal));
            Assert.Null(CommandOutputScope.Current);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Check_config_and_startup_reject_a_misconfigured_agent_command()
    {
        var directory = NewDirectory();
        try
        {
            var grouped = Invoke(
                directory,
                ["check-config"],
                commands => commands.AddGroup("registry", "Registry commands.", group => group.Add<VisibleWithoutRiskCommand>()));
            Assert.Equal(ExitCodes.Error, grouped.Code);
            Assert.Contains("registry visible-without-risk", grouped.Error, StringComparison.Ordinal);
            Assert.Contains("CommandRisk", grouped.Error, StringComparison.Ordinal);
            Assert.False(VisibleWithoutRiskCommand.Executed);

            var command = Invoke(directory, ["visible-without-risk"], commands =>
            {
                VisibleWithoutRiskCommand.Reset();
                commands.Add<VisibleWithoutRiskCommand>();
            });
            Assert.Equal(ExitCodes.Error, command.Code);
            Assert.Contains("requires a CommandRisk", command.Error, StringComparison.Ordinal);
            Assert.False(VisibleWithoutRiskCommand.Executed);

            var dryRun = Invoke(directory, ["check-config"], commands => commands.Add<ReadOnlyDryRunCommand>());
            Assert.Equal(ExitCodes.Error, dryRun.Code);
            Assert.Contains("SupportsDryRun", dryRun.Error, StringComparison.Ordinal);

            var undefined = Invoke(directory, ["undefined-risk"], commands => commands.Add<UndefinedRiskCommand>());
            Assert.Equal(ExitCodes.Error, undefined.Code);
            Assert.Contains("not a defined value", undefined.Error, StringComparison.Ordinal);

            var error = new StringWriter();
            var previousError = Console.Error;
            Console.SetError(error);
            try
            {
                var run = Invoke(directory, ["run"], commands => commands.Add<VisibleWithoutRiskCommand>());
                Assert.Equal(ExitCodes.Error, run.Code);
                Assert.Contains("CommandRisk", error.ToString(), StringComparison.Ordinal);
            }
            finally
            {
                Console.SetError(previousError);
            }

            var valid = Invoke(directory, ["check-config"], commands => commands.Add<ScopeProbeCommand>());
            Assert.Equal(ExitCodes.Success, valid.Code);
            Assert.Contains("Configuration is valid.", valid.Output, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task In_process_invocation_rejects_invalid_agent_metadata()
    {
        var directory = NewDirectory();
        try
        {
            var app = WorkerApp.CreateBuilder<CommandAgentMetadataTests>(["--instance-dir", directory]);
            app.UseOperatingSystemIntegration(false);
            app.Commands.Add<VisibleWithoutRiskCommand>();
            using var host = app.BuildHost(contentRoot: directory, operatingSystemIntegration: false).Build();
            await using var scope = host.Services.CreateAsyncScope();
            var registration = app.Commands.Catalog.Find("visible-without-risk");

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                registration!.InvokeAsync(scope, new TestCommandArgs(), new RecordingOutput(), CancellationToken.None));

            Assert.Contains("CommandRisk", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Sensitive_values_are_masked_in_parse_errors_help_and_command_failures()
    {
        const string secret = "super-secret-token";
        var parsed = WorkerCommands.Create(["pin", "--pin", "abcd9999"]).Add<PinCommand>().Parse(["pin", "--pin", "abcd9999"]);
        var parseError = Assert.Single(parsed.Errors).Message;
        Assert.DoesNotContain("abcd9999", parseError, StringComparison.Ordinal);
        Assert.Contains(SecretMask.Mask("abcd9999"), parseError, StringComparison.Ordinal);

        var directory = NewDirectory();
        try
        {
            var help = new StringWriter();
            var helpCode = WorkerCommands.Create([]).Add<SecretCommand>().Parse(["help", "secret"]).Invoke(new InvocationConfiguration
            {
                Output = help,
                Error = new StringWriter(),
            });
            Assert.Equal(ExitCodes.Success, helpCode);
            Assert.DoesNotContain(secret, help.ToString(), StringComparison.Ordinal);
            Assert.Contains(SecretMask.Mask(secret), help.ToString(), StringComparison.Ordinal);

            var failed = Invoke(directory, ["secret", "--token", secret], commands => commands.Add<SecretCommand>());
            Assert.Equal(ExitCodes.Error, failed.Code);
            Assert.DoesNotContain(secret, failed.Output, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, failed.Error, StringComparison.Ordinal);
            Assert.Contains("****", failed.Error, StringComparison.Ordinal);

            var json = Invoke(directory, ["secret", "--json", "--token", secret], commands => commands.Add<SecretCommand>());
            Assert.Equal(ExitCodes.Error, json.Code);
            Assert.DoesNotContain(secret, json.Output, StringComparison.Ordinal);
            Assert.Contains("****", json.Output, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string NewDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "wka" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static (int Code, string Output, string Error) Invoke(
        string directory,
        string[] args,
        Action<WorkerCommands> configure)
    {
        var full = args.Concat(["--instance-dir", directory]).ToArray();
        var output = new StringWriter();
        var error = new StringWriter();
        var commands = WorkerCommands.Create(full);
        configure(commands);
        var code = commands.Parse(full).Invoke(new InvocationConfiguration
        {
            Output = output,
            Error = error,
        });
        return (code, output.ToString(), error.ToString());
    }

    private static void AssertParameter(
        CommandSpec spec,
        string name,
        Type valueType,
        bool required,
        string[]? allowed,
        bool sensitive)
    {
        var parameter = Assert.Single(spec.Parameters, item => item.Name == name);
        Assert.Equal(valueType, parameter.ValueType);
        Assert.Equal(required, parameter.IsRequired);
        Assert.Equal(sensitive, parameter.IsSensitive);
        if (allowed is null)
        {
            Assert.Null(parameter.AllowedValues);
            return;
        }

        Assert.Equal(allowed, parameter.AllowedValues);
    }

    private enum MetadataColor
    {
        Red,
        Green,
        Blue,
    }

    [Flags]
    private enum MetadataFlags
    {
        None = 0,
        Read = 1,
        Write = 2,
    }

    private sealed class MetadataCommand : IWorkerCommand
    {
        public static CommandSpec Spec { get; } = new("metadata", "Every supported parameter.")
        {
            new CommandOption<string>("--text", "Text.") { Required = true, IsSensitive = true },
            new CommandOption<bool>("--flag", "Flag."),
            new CommandOption<int>("--count", "Count."),
            new CommandOption<long>("--size", "Size."),
            new CommandOption<double>("--ratio", "Ratio."),
            new CommandOption<decimal>("--amount", "Amount."),
            new CommandOption<TimeSpan>("--delay", "Delay."),
            new CommandOption<DateOnly>("--day", "Day."),
            new CommandOption<DateTimeOffset>("--at", "Instant."),
            new CommandOption<FileInfo>("--file", "File."),
            new CommandOption<DirectoryInfo>("--folder", "Folder."),
            new CommandOption<string[]>("--texts", "Texts.") { IsSensitive = true },
            new CommandOption<bool[]>("--flags", "Flags."),
            new CommandOption<int[]>("--counts", "Counts."),
            new CommandOption<long[]>("--sizes", "Sizes."),
            new CommandOption<double[]>("--ratios", "Ratios."),
            new CommandOption<decimal[]>("--amounts", "Amounts."),
            new CommandOption<TimeSpan[]>("--delays", "Delays."),
            new CommandOption<DateOnly[]>("--days", "Days."),
            new CommandOption<DateTimeOffset[]>("--ats", "Instants."),
            new CommandOption<FileInfo[]>("--files", "Files."),
            new CommandOption<DirectoryInfo[]>("--folders", "Folders."),
            new EnumCommandOption<MetadataColor>("--color", "Color."),
            new EnumArrayCommandOption<MetadataColor>("--colors", "Colors."),
            new EnumCommandOption<MetadataFlags>("--mode", "Mode."),
            new CommandArgument<string>("label", "Label.") { IsSensitive = true },
            new CommandArgument<string>("note", "Note.") { Required = false },
            new EnumCommandArgument<MetadataColor>("shade", "Shade."),
            new EnumArrayCommandArgument<MetadataColor>("shades", "Shades.") { Required = false },
        };

        public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken) =>
            Task.FromResult(ExitCodes.Success);
    }

    private sealed class ScopeProbeCommand : IWorkerCommand
    {
        public static readonly CommandOption<string> NameOption = new("--name", "Name.") { Required = true };

        public static CommandSpec Spec { get; } = new CommandSpec("scope-probe", "Writes one name.")
        {
            NameOption,
        }.ForAgents(CommandRisk.ReadOnly);

        public static string? Seen { get; private set; }

        public static bool SawOutputScope { get; private set; }

        public static void Reset()
        {
            Seen = null;
            SawOutputScope = false;
        }

        public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
        {
            SawOutputScope = CommandOutputScope.Current is not null;
            Seen = args.Get(NameOption);
            CommandOutputScope.Current?.WriteLine(Seen);
            return Task.FromResult(ExitCodes.Success);
        }
    }

    private sealed class TelemetryProbe : IWorkerCommand
    {
        public static CommandSpec Spec { get; } = new("telemetry-probe", "Records telemetry.");

        static bool IWorkerCommand.EnableTelemetry => true;

        public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken) =>
            Task.FromResult(ExitCodes.Success);
    }

    private sealed class VisibleWithoutRiskCommand : IWorkerCommand
    {
        public static CommandSpec Spec { get; } = new("visible-without-risk", "Missing risk.")
        {
            AgentVisible = true,
        };

        public static bool Executed { get; private set; }

        public static void Reset() => Executed = false;

        public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
        {
            Executed = true;
            return Task.FromResult(ExitCodes.Success);
        }
    }

    private sealed class ReadOnlyDryRunCommand : IWorkerCommand
    {
        public static CommandSpec Spec { get; } = new CommandSpec("readonly-dry-run", "Dry run of a read.")
            .ForAgents(CommandRisk.ReadOnly, dryRun: true);

        public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken) =>
            Task.FromResult(ExitCodes.Success);
    }

    private sealed class UndefinedRiskCommand : IWorkerCommand
    {
        public static CommandSpec Spec { get; } = new("undefined-risk", "Undefined risk.")
        {
            AgentVisible = true,
            Risk = (CommandRisk)42,
        };

        public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken) =>
            Task.FromResult(ExitCodes.Success);
    }

    private sealed class PinCommand : IWorkerCommand
    {
        public static readonly CommandOption<int> Pin = new("--pin", "Pin.")
        {
            Required = true,
            IsSensitive = true,
        };

        public static CommandSpec Spec { get; } = new("pin", "Reads a pin.") { Pin };

        public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken) =>
            Task.FromResult(ExitCodes.Success);
    }

    private sealed class SecretCommand : IWorkerCommand
    {
        public static readonly CommandOption<string> Token = new("--token", "Token.")
        {
            Required = true,
            IsSensitive = true,
            DefaultValue = "super-secret-token",
        };

        public static CommandSpec Spec { get; } = new CommandSpec("secret", "Reads a token.")
        {
            Token,
        }.ForAgents(CommandRisk.ReadOnly);

        public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("token was " + args.Get(Token));
    }
}
