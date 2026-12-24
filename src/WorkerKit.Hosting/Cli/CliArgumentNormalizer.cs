namespace WorkerKit.Hosting.Cli;

/// <summary>
/// Produces the argument array passed to the System.CommandLine parser. The original arguments are never modified,
/// so the host and <c>IConfiguration</c> still see every command-line configuration override.
/// </summary>
/// <remarks>
/// <para>
/// ASP.NET Core host settings are recognized case-insensitively and with a <c>/</c> prefix.
/// <c>WebApplicationFactory&lt;TEntryPoint&gt;</c> turns host configuration into arguments, and an
/// <c>ASPNETCORE_ENVIRONMENT</c> environment variable becomes <c>--ENVIRONMENT=...</c>. Such tokens are rewritten
/// to the registered names <c>--environment</c>, <c>--contentRoot</c>, and <c>--applicationName</c>.
/// </para>
/// <para>
/// When the arguments select the root command or <c>run</c>, configuration overrides of the form
/// <c>--Section:Key=Value</c> or <c>--Section:Key Value</c> are removed for parsing. When the host runs on
/// <c>Microsoft.AspNetCore.TestHost.TestServer</c>, every other <c>--Key=Value</c> or <c>--Key Value</c> switch that the
/// command tree does not define is removed as well, because <c>WebApplicationFactory.UseSetting</c> passes settings
/// that way (including empty parent keys such as <c>--Section=</c>). Other commands keep strict unknown-option errors.
/// </para>
/// </remarks>
internal static class CliArgumentNormalizer
{
    private static readonly string[] HostSettings = ["--environment", "--contentRoot", "--applicationName"];

    private static readonly HashSet<string> HostSwitchesWithValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "--instance",
        "--instance-dir",
        "--environment",
        "-e",
        "--contentRoot",
        "--applicationName",
        "--urls",
    };

    /// <summary>Returns <paramref name="args"/> or a normalized copy for parsing.</summary>
    /// <param name="root">The built root command, used to recognize defined options and commands.</param>
    /// <param name="args">Original arguments.</param>
    /// <param name="testServer">True when the prebuilt host runs on ASP.NET Core <c>TestServer</c>.</param>
    public static string[] Normalize(RootCommand root, string[] args, bool testServer)
    {
        List<string>? result = null;
        for (var i = 0; i < args.Length; i++)
        {
            var canonical = CanonicalHostSetting(args[i]);
            if (canonical is not null)
            {
                result ??= [.. args[..i]];
                result.Add(canonical);
            }
            else
            {
                result?.Add(args[i]);
            }
        }

        var working = result?.ToArray() ?? args;
        if (!SelectsRootOrRun(root, working))
        {
            return working;
        }

        var defined = DefinedOptions(root);
        List<string>? kept = null;
        var endOfOptions = false;
        for (var i = 0; i < working.Length; i++)
        {
            var token = working[i];
            if (!endOfOptions && token == "--")
            {
                endOfOptions = true;
            }

            if (!endOfOptions && TryGetSwitchKey(token, out var key, out var hasValue))
            {
                var name = "--" + key;
                var configurationOverride = key.Contains(':', StringComparison.Ordinal)
                    || (testServer && !defined.Contains(name) && !IsShortOrKnownFlag(token, defined));
                if (configurationOverride)
                {
                    kept ??= [.. working[..i]];
                    if (!hasValue && i + 1 < working.Length && working[i + 1] != "--" && !IsCommand(root, working[i + 1]))
                    {
                        // "--Section:Key Value": the next token is the value.
                        i++;
                    }

                    continue;
                }
            }

            kept?.Add(token);
        }

        return kept?.ToArray() ?? working;
    }

    private static bool IsShortOrKnownFlag(string token, HashSet<string> defined)
    {
        // Single-dash tokens such as -h, -?, and bundled short options are never configuration overrides.
        if (token.Length > 1 && token[0] == '-' && token[1] != '-')
        {
            return true;
        }

        var key = token.AsSpan(token[0] == '/' ? 1 : 2);
        var separator = key.IndexOf('=');
        if (separator >= 0)
        {
            key = key[..separator];
        }

        return defined.Contains("--" + key.ToString()) || key is "help" or "version";
    }

    private static string? CanonicalHostSetting(string token)
    {
        if (token.Length < 2 || (token[0] != '/' && !(token[0] == '-' && token[1] == '-')))
        {
            return null;
        }

        var prefixLength = token[0] == '/' ? 1 : 2;
        var rest = token.AsSpan(prefixLength);
        var separator = rest.IndexOf('=');
        var key = separator >= 0 ? rest[..separator] : rest;
        foreach (var setting in HostSettings)
        {
            if (key.Equals(setting.AsSpan(2), StringComparison.OrdinalIgnoreCase))
            {
                if (prefixLength == 2 && key.SequenceEqual(setting.AsSpan(2)))
                {
                    return null;
                }

                return setting + token[(prefixLength + key.Length)..];
            }
        }

        return null;
    }

    private static bool TryGetSwitchKey(string token, out string key, out bool hasValue)
    {
        key = string.Empty;
        hasValue = false;
        if (token.Length < 3 || !(token[0] == '-' && token[1] == '-'))
        {
            return false;
        }

        var rest = token.AsSpan(2);
        if (rest.Length == 0 || rest[0] == '-')
        {
            return false;
        }

        var separator = rest.IndexOf('=');
        hasValue = separator >= 0;
        key = (separator >= 0 ? rest[..separator] : rest).ToString();
        return true;
    }

    private static HashSet<string> DefinedOptions(RootCommand root)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        void Add(Command command)
        {
            foreach (var option in command.Options)
            {
                names.Add(option.Name);
                foreach (var alias in option.Aliases)
                {
                    names.Add(alias);
                }
            }
        }

        Add(root);
        if (root.Subcommands.FirstOrDefault(command => command.Name == "run") is { } run)
        {
            Add(run);
        }

        return names;
    }

    private static bool IsCommand(RootCommand root, string token) =>
        root.Subcommands.Any(command =>
            string.Equals(command.Name, token, StringComparison.Ordinal)
            || command.Aliases.Contains(token, StringComparer.Ordinal));

    private static bool SelectsRootOrRun(RootCommand root, string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            var token = args[i];
            if (token == "--")
            {
                return i + 1 >= args.Length || string.Equals(args[i + 1], "run", StringComparison.Ordinal);
            }

            if (token.Length > 1 && (token[0] == '-' || token[0] == '/'))
            {
                if (token is "--help" or "-h" or "-?" or "/?" || token.Equals("--version", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                if (!token.Contains('=', StringComparison.Ordinal)
                    && (HostSwitchesWithValues.Contains(token) || token.Contains(':', StringComparison.Ordinal)))
                {
                    // "--instance name" or "--Section:Key Value": the next token is the option value, not a command.
                    i++;
                }

                continue;
            }

            return string.Equals(token, "run", StringComparison.Ordinal);
        }

        return true;
    }
}
