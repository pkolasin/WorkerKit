namespace WorkerKit.Hosting.AspNetCore;

/// <summary>
/// Classifies command-line arguments before the host is built, so <see cref="WorkerWebHostBuilderExtensions.AddWorkerKitWebHost"/>
/// can configure console and file logging for CLI commands the same way <c>WorkerApp</c> does after it parses arguments.
/// </summary>
internal static class WebCommandLine
{
    private static readonly HashSet<string> ValueOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "--instance",
        "--instance-dir",
        "--environment",
        "-e",
        "--contentRoot",
        "--applicationName",
        "--urls",
    };

    /// <summary>True when the arguments select <c>run</c> (explicitly or by default) and do not request help or version.</summary>
    public static bool IsRun(string[] args)
    {
        var command = FirstCommand(args, out var helpOrVersion);
        return !helpOrVersion && (command is null || string.Equals(command, "run", StringComparison.Ordinal));
    }

    /// <summary>True when <c>--json</c> is present before <c>--</c>.</summary>
    public static bool HasJson(string[] args)
    {
        foreach (var arg in args)
        {
            if (arg == "--")
            {
                return false;
            }

            if (string.Equals(arg, "--json", StringComparison.OrdinalIgnoreCase)
                || string.Equals(arg, "--json=true", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string? FirstCommand(string[] args, out bool helpOrVersion)
    {
        helpOrVersion = false;
        for (var index = 0; index < args.Length; index++)
        {
            var arg = args[index];
            if (arg == "--")
            {
                return index + 1 < args.Length ? args[index + 1] : null;
            }

            if (arg.StartsWith('-') && arg.Length > 1)
            {
                if (arg is "--help" or "-h" or "-?" or "/?" || arg.Equals("--version", StringComparison.OrdinalIgnoreCase))
                {
                    helpOrVersion = true;
                }

                if (!arg.Contains('=') && ValueOptions.Contains(arg))
                {
                    index++;
                }

                continue;
            }

            return arg;
        }

        return null;
    }
}
