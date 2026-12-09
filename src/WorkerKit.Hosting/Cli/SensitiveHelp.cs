using System.CommandLine.Help;
using System.CommandLine.Invocation;
using System.Globalization;

namespace WorkerKit.Hosting.Cli;

/// <summary>
/// Masks sensitive default values in System.CommandLine help.
/// <c>help &lt;command&gt;</c> and <c>--help</c> share that help action.
/// </summary>
internal static class SensitiveHelp
{
    public static void Wrap(RootCommand root, WorkerCommandCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(catalog);
        var secrets = Defaults(catalog);
        if (secrets.Count == 0)
        {
            return;
        }

        var help = root.Options.OfType<HelpOption>().FirstOrDefault();
        if (help?.Action is not SynchronousCommandLineAction action || action is SensitiveHelpAction)
        {
            return;
        }

        help.Action = new SensitiveHelpAction(action, secrets);
    }

    private static List<string> Defaults(WorkerCommandCatalog catalog)
    {
        var values = new List<string>();
        foreach (var command in catalog.Commands)
        {
            foreach (var parameter in command.Spec.Parameters)
            {
                if (!parameter.IsSensitive)
                {
                    continue;
                }

                foreach (var text in Display(parameter))
                {
                    if (!string.IsNullOrEmpty(text) && !values.Contains(text, StringComparer.Ordinal))
                    {
                        values.Add(text);
                    }
                }
            }
        }

        values.Sort(static (left, right) => right.Length.CompareTo(left.Length));
        return values;
    }

    private static IEnumerable<string> Display(CommandParameter parameter) => parameter switch
    {
        CommandValue<string> value => One(value, static text => text),
        CommandValue<int> value => One(value, static number => number.ToString(CultureInfo.InvariantCulture)),
        CommandValue<long> value => One(value, static number => number.ToString(CultureInfo.InvariantCulture)),
        CommandValue<double> value => One(value, static number => number.ToString(CultureInfo.InvariantCulture)),
        CommandValue<decimal> value => One(value, static number => number.ToString(CultureInfo.InvariantCulture)),
        CommandValue<bool> value => One(value, static flag => flag ? "true" : "false"),
        CommandValue<TimeSpan> value => One(value, static time => time.ToString(null, CultureInfo.InvariantCulture)),
        CommandValue<DateOnly> value => One(value, static day => day.ToString(CultureInfo.InvariantCulture)),
        CommandValue<DateTimeOffset> value => One(value, static instant => instant.ToString(CultureInfo.InvariantCulture)),
        CommandValue<FileInfo> value => One(value, static file => file.ToString()),
        CommandValue<DirectoryInfo> value => One(value, static directory => directory.ToString()),
        CommandValue<string[]> value => Many(value, static text => text),
        _ => [],
    };

    private static IEnumerable<string> One<T>(CommandValue<T> value, Func<T, string?> format)
    {
        if (value.TryGetDefault(out var fallback) && fallback is not null)
        {
            var text = format(fallback);
            if (!string.IsNullOrEmpty(text))
            {
                yield return text;
            }
        }
    }

    private static IEnumerable<string> Many<T>(CommandValue<T[]> value, Func<T, string?> format)
    {
        if (!value.TryGetDefault(out var fallback) || fallback is null)
        {
            yield break;
        }

        foreach (var item in fallback)
        {
            if (item is null)
            {
                continue;
            }

            var text = format(item);
            if (!string.IsNullOrEmpty(text))
            {
                yield return text;
            }
        }
    }

    private sealed class SensitiveHelpAction : SynchronousCommandLineAction
    {
        private readonly SynchronousCommandLineAction _inner;
        private readonly IReadOnlyList<string> _secrets;

        public SensitiveHelpAction(SynchronousCommandLineAction inner, IReadOnlyList<string> secrets)
        {
            _inner = inner;
            _secrets = secrets;
        }

        public override bool ClearsParseErrors => true;

        public override int Invoke(ParseResult parseResult)
        {
            ArgumentNullException.ThrowIfNull(parseResult);
            var configuration = parseResult.InvocationConfiguration;
            var original = configuration.Output;
            var output = original ?? Console.Out;
            var buffer = new StringWriter();
            configuration.Output = buffer;
            try
            {
                var code = _inner.Invoke(parseResult);
                output.Write(Mask(buffer.ToString()));
                return code;
            }
            finally
            {
                configuration.Output = original ?? Console.Out;
            }
        }

        private string Mask(string text)
        {
            foreach (var secret in _secrets)
            {
                text = text.Replace(
                    "[default: " + secret + "]",
                    "[default: " + SecretMask.Mask(secret) + "]",
                    StringComparison.Ordinal);
            }

            return text;
        }
    }
}
