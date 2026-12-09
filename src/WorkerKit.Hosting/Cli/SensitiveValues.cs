using System.CommandLine.Parsing;

namespace WorkerKit.Hosting.Cli;

/// <summary>Marks sensitive command values so <see cref="IRedactor.Redact"/> can remove them.</summary>
internal static class SensitiveValues
{
    public static void MarkParse(
        IRedactor? redactor,
        CommandSpec spec,
        ParseResult parse,
        IReadOnlyDictionary<CommandParameter, Symbol> symbols)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(parse);
        ArgumentNullException.ThrowIfNull(symbols);
        if (redactor is null)
        {
            return;
        }

        foreach (var parameter in spec.Parameters)
        {
            if (!parameter.IsSensitive || !symbols.TryGetValue(parameter, out var symbol))
            {
                continue;
            }

            if (parse.GetResult(symbol) is not { } result)
            {
                continue;
            }

            foreach (var token in result.Tokens)
            {
                Mark(redactor, token.Value);
            }
        }

        MarkArgs(redactor, spec, new ParsedCommandArgs(parse, symbols));
    }

    public static void MarkArgs(IRedactor? redactor, CommandSpec spec, ICommandArgs args)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(args);
        if (redactor is null)
        {
            return;
        }

        foreach (var parameter in spec.Parameters)
        {
            if (!parameter.IsSensitive)
            {
                continue;
            }

            switch (parameter)
            {
                case CommandOption<string> option:
                    Mark(redactor, args.Get(option));
                    break;
                case CommandArgument<string> argument:
                    Mark(redactor, args.Get(argument));
                    break;
                case CommandOption<string[]> options:
                    MarkMany(redactor, args.Get(options));
                    break;
                case CommandArgument<string[]> arguments:
                    MarkMany(redactor, args.Get(arguments));
                    break;
            }
        }
    }

    public static void Mark(IRedactor redactor, string? value)
    {
        ArgumentNullException.ThrowIfNull(redactor);
        if (string.IsNullOrWhiteSpace(value) || value.Length < 4)
        {
            return;
        }

        redactor.MarkValue(value);
    }

    private static void MarkMany(IRedactor redactor, IReadOnlyList<string>? values)
    {
        if (values is null)
        {
            return;
        }

        foreach (var value in values)
        {
            Mark(redactor, value);
        }
    }
}
