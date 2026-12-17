using System.Globalization;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;
using WorkerKit.Abstractions.Commands;

namespace WorkerKit.Mcp.Tests;

public sealed class CallLog
{
    public int Count { get; set; }

    public bool DryRun { get; set; }

    public string? Id { get; set; }
}

public enum EchoKind
{
    Alpha,
    Beta,
}

public sealed class EchoCommand(CallLog log, ICommandOutput output) : IWorkerCommand
{
    public static readonly CommandOption<string> Name = new("--name", "Display name.") { Required = true };

    public static readonly CommandOption<int> Count = new("--count", "How many.") { Required = true };

    public static readonly CommandOption<bool> Flag = new("--flag", "Sets the flag.");

    public static readonly CommandOption<long> Size = new("--size", "Byte length.");

    public static readonly CommandOption<double> Ratio = new("--ratio", "Ratio.");

    public static readonly CommandOption<decimal> Amount = new("--amount", "Amount.");

    public static readonly CommandOption<TimeSpan> Delay = new("--delay", "Delay.");

    public static readonly CommandOption<DateOnly> Day = new("--day", "Day.");

    public static readonly CommandOption<DateTimeOffset> Instant = new("--instant", "Instant.");

    public static readonly EnumCommandOption<EchoKind> Kind = new("--kind", "Kind.");

    public static readonly CommandOption<string[]> Tags = new("--tag", "Tags.");

    public static readonly CommandOption<FileInfo> File = new("--file", "File.");

    public static readonly CommandOption<DirectoryInfo> Directory = new("--directory", "Directory.");

    public static CommandSpec Spec { get; } = new CommandSpec("echo", "Echo the parsed arguments.")
    {
        Name,
        Count,
        Flag,
        Size,
        Ratio,
        Amount,
        Delay,
        Day,
        Instant,
        Kind,
        Tags,
        File,
        Directory,
    }.ForAgents(CommandRisk.ReadOnly);

    public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        log.Count++;
        var result = new EchoResult
        {
            Name = args.Get(Name) ?? "",
            Count = args.Get(Count),
            Flag = args.Get(Flag),
            Size = args.Get(Size),
            Ratio = args.Get(Ratio).ToString("0.0", CultureInfo.InvariantCulture),
            Amount = args.Get(Amount).ToString("0.00", CultureInfo.InvariantCulture),
            Delay = args.Get(Delay).ToString("c", CultureInfo.InvariantCulture),
            Day = args.Get(Day).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            Instant = args.Get(Instant).ToString("O", CultureInfo.InvariantCulture),
            Kind = args.Get(Kind).ToString(),
            Tags = args.Get(Tags) ?? [],
            File = args.Get(File)?.Name ?? "",
            Directory = args.Get(Directory)?.Name ?? "",
        };
        output.WriteResult(result, FixtureJsonContext.Default.EchoResult);
        return Task.FromResult(0);
    }
}

public sealed class CheckVatStyleCommand : IWorkerCommand
{
    public static CommandSpec Spec { get; } = new CommandSpec("check-vat", "Check one number.")
        .ForAgents(CommandRisk.ReadOnly, openWorld: true);

    public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken) => Task.FromResult(0);
}

public sealed class ProbeCommand : IWorkerCommand
{
    public static CommandSpec Spec { get; } = new CommandSpec("probe", "Probe one record.").ForAgents(CommandRisk.ReadOnly);

    public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken) => Task.FromResult(0);
}

public sealed class HiddenCommand : IWorkerCommand
{
    public static CommandSpec Spec { get; } = new CommandSpec("hidden", "Not for agents.");

    public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken) => Task.FromResult(0);
}

public sealed class MutateCommand(CallLog log) : IWorkerCommand
{
    public static readonly CommandOption<string> Id = new("--id", "Record id.") { Required = true };

    public static CommandSpec Spec { get; } = new CommandSpec("mutate", "Change one record.")
    {
        Id,
    }.ForAgents(CommandRisk.Mutating, idempotent: true);

    public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
    {
        log.Count++;
        log.Id = args.Get(Id);
        return Task.FromResult(0);
    }
}

public sealed class PurgeCommand(CallLog log) : IWorkerCommand
{
    public static readonly CommandOption<string> Id = new("--id", "Record id.") { Required = true };

    public static readonly CommandOption<bool> DryRun = new("--dry-run", "Preview the removal.");

    public static CommandSpec Spec { get; } = new CommandSpec("purge", "Remove one record.")
    {
        Id,
        DryRun,
    }.ForAgents(CommandRisk.Destructive, dryRun: true);

    public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
    {
        log.Count++;
        log.Id = args.Get(Id);
        log.DryRun = args.Get(DryRun);
        return Task.FromResult(0);
    }
}

public sealed class SecretCommand(CallLog log, ICommandOutput output) : IWorkerCommand
{
    public static readonly CommandOption<string> Id = new("--id", "Record id.") { Required = true };

    public static readonly CommandOption<string> Token = new("--token", "Secret token.") { IsSensitive = true };

    public static CommandSpec Spec { get; } = new CommandSpec("secret", "Read one record without taking a secret.")
    {
        Id,
        Token,
    }.ForAgents(CommandRisk.ReadOnly);

    public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
    {
        log.Count++;
        output.WriteResult(new TextResult { Text = args.Get(Id) ?? "" }, FixtureJsonContext.Default.TextResult);
        return Task.FromResult(0);
    }
}

public sealed class LeakCommand(IConfiguration configuration, ICommandOutput output) : IWorkerCommand
{
    public static readonly CommandOption<bool> Throw = new("--throw", "Throw the configured secret.");

    public static CommandSpec Spec { get; } = new CommandSpec("leak", "Write a configured secret.")
    {
        Throw,
    }.ForAgents(CommandRisk.ReadOnly);

    public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
    {
        var secret = configuration["Demo:Password"] ?? "";
        if (args.Get(Throw))
        {
            throw new InvalidOperationException("failed " + secret);
        }

        output.WriteResult(new TextResult { Text = "value " + secret }, FixtureJsonContext.Default.TextResult);
        return Task.FromResult(0);
    }
}

public sealed class FailCommand(ICommandOutput output) : IWorkerCommand
{
    public static CommandSpec Spec { get; } = new CommandSpec("fail", "Fail on purpose.").ForAgents(CommandRisk.ReadOnly);

    public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
    {
        output.WriteError("boom");
        return Task.FromResult(1);
    }
}

public sealed class EchoResult
{
    public string Name { get; set; } = "";

    public int Count { get; set; }

    public bool Flag { get; set; }

    public long Size { get; set; }

    public string Ratio { get; set; } = "";

    public string Amount { get; set; } = "";

    public string Delay { get; set; } = "";

    public string Day { get; set; } = "";

    public string Instant { get; set; } = "";

    public string Kind { get; set; } = "";

    public string[] Tags { get; set; } = [];

    public string File { get; set; } = "";

    public string Directory { get; set; } = "";
}

public sealed class TextResult
{
    public string Text { get; set; } = "";
}

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Serialization)]
[JsonSerializable(typeof(EchoResult))]
[JsonSerializable(typeof(TextResult))]
public partial class FixtureJsonContext : JsonSerializerContext
{
}
