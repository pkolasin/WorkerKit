using WorkerKit.Hosting.Health;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using WorkerKit.Abstractions.Identity;
using WorkerKit.Abstractions.Options;
using WorkerKit.Hosting.Cli.Handlers;
using WorkerKit.Hosting.Configuration;

namespace WorkerKit.Hosting.Cli;

/// <summary>
/// Runs the <c>version</c> and <c>health</c> commands without building a host.
/// Hosts that build their application before dispatching the CLI, such as an ASP.NET Core host that calls
/// <c>builder.Build()</c> before <c>RunWorkerKitAsync()</c>, can use this to answer <c>version</c> and <c>health</c>
/// even when application startup would fail, for example because certificates or a database are not configured.
/// </summary>
public static class WorkerEarlyCommands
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

    private static readonly HashSet<string> FlagOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "--json",
        "--json=true",
        "--json=false",
        "--telemetry",
        "--telemetry=true",
        "--telemetry=false",
    };

    /// <summary>
    /// Runs <c>version</c> (<c>--version</c>) or <c>health</c> when <paramref name="args"/> selects one of them.
    /// </summary>
    /// <param name="args">Command-line arguments.</param>
    /// <param name="identity">Application identity. When null, <see cref="AppIdentity.Current"/> is used.</param>
    /// <param name="contentRoot">
    /// Directory that holds <c>appsettings.json</c>. When null, <see cref="AppContext.BaseDirectory"/> is used.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// The exit code when the command was handled. <see langword="null"/> when <paramref name="args"/> selects another
    /// command, requests help, or contains an argument this method does not recognize. The caller then continues normally.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="args"/> is null.</exception>
    /// <remarks>
    /// <para>
    /// Neither command builds a host, starts Kestrel, acquires the instance lock, or creates instance directories.
    /// <c>health</c> resolves the instance directory from <c>--instance-dir</c>, <c>--instance</c>, and the identity's
    /// environment variables, reads <c>health.json</c>, and uses the same exit codes as the <c>health</c> command.
    /// Staleness uses <c>Health</c> options from <c>appsettings.json</c>, <c>appsettings.{Environment}.json</c>,
    /// the instance <c>appsettings</c> files, and environment variables.
    /// </para>
    /// <para>
    /// <c>help</c>, <c>--help</c>, <c>modules</c>, <c>check-config</c>, and application commands return <see langword="null"/>,
    /// because listing commands needs the full command tree.
    /// </para>
    /// </remarks>
    public static Task<int?> TryRunAsync(
        string[] args,
        WorkerAppIdentity? identity = null,
        string? contentRoot = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        cancellationToken.ThrowIfCancellationRequested();
        var kind = Classify(args, out var json);
        if (kind == EarlyCommand.None)
        {
            return Task.FromResult<int?>(null);
        }

        var application = identity ?? AppIdentity.Current;
        try
        {
            var code = kind == EarlyCommand.Version
                ? RunVersion(application, json)
                : RunHealth(args, application, contentRoot ?? AppContext.BaseDirectory, json);
            return Task.FromResult<int?>(code);
        }
        catch (ArgumentException exception)
        {
            Console.Error.WriteLine(exception.Message);
            return Task.FromResult<int?>(ExitCodes.Error);
        }
    }

    private static int RunVersion(WorkerAppIdentity identity, bool json)
    {
        if (!json)
        {
            return new VersionHandler(new ConsoleCommandOutput()).Execute(identity);
        }

        var output = new JsonCommandOutput();
        int code;
        using (CommandOutputScope.Begin(output))
        {
            code = new VersionHandler(new ConsoleCommandOutput()).Execute(identity);
        }

        output.Flush(Console.Out, code);
        return code;
    }

    private static int RunHealth(string[] args, WorkerAppIdentity identity, string contentRoot, bool json)
    {
        var root = Path.GetFullPath(contentRoot);
        var environmentName = ReadEnvironmentName(args);
        var location = InstanceLocator.Resolve(args, Environment.GetEnvironmentVariable, root, identity);

        var configuration = new ConfigurationBuilder()
            .SetBasePath(root)
            .AddJsonFile("appsettings.json", optional: true)
            .AddJsonFile($"appsettings.{environmentName}.json", optional: true);
        if (!location.IsDefault && Directory.Exists(location.Directory))
        {
            configuration.AddJsonFile(Path.Combine(location.Directory, "appsettings.json"), optional: true);
            configuration.AddJsonFile(Path.Combine(location.Directory, $"appsettings.{environmentName}.json"), optional: true);
        }

        configuration.AddEnvironmentVariables();
        var built = configuration.Build();
        var health = new HealthOptions();
        OptionsBinding.Bind(health, built.GetSection(HealthOptions.SectionName));
        var instance = InstanceEnvironment.Create(location, root, built);

        int Execute(ICommandOutput output) =>
            new HealthHandler(output, instance, new StaticHealthOptionsMonitor(health), TimeProvider.System).Execute();

        if (!json)
        {
            return Execute(new ConsoleCommandOutput());
        }

        var jsonOutput = new JsonCommandOutput();
        int code;
        using (CommandOutputScope.Begin(jsonOutput))
        {
            code = Execute(new ConsoleCommandOutput());
        }

        jsonOutput.Flush(Console.Out, code);
        return code;
    }

    private static int RunWorkers(string[] args, WorkerAppIdentity identity, string contentRoot, bool json, CancellationToken cancellationToken)
    {
        var root = Path.GetFullPath(contentRoot);
        var environmentName = ReadEnvironmentName(args);
        var location = InstanceLocator.Resolve(args, Environment.GetEnvironmentVariable, root, identity);

        var configuration = new ConfigurationBuilder()
            .SetBasePath(root)
            .AddJsonFile("appsettings.json", optional: true)
            .AddJsonFile($"appsettings.{environmentName}.json", optional: true);
        if (!location.IsDefault && Directory.Exists(location.Directory))
        {
            configuration.AddJsonFile(Path.Combine(location.Directory, "appsettings.json"), optional: true);
            configuration.AddJsonFile(Path.Combine(location.Directory, $"appsettings.{environmentName}.json"), optional: true);
        }

        configuration.AddEnvironmentVariables();
        var built = configuration.Build();
        var health = new HealthOptions();
        OptionsBinding.Bind(health, built.GetSection(HealthOptions.SectionName));
        var instance = InstanceEnvironment.Create(location, root, built);
        var reader = new FileWorkerStatusReader(instance, new StaticHealthOptionsMonitor(health), TimeProvider.System);

        int Execute(ICommandOutput output) =>
            new WorkersHandler(output, reader).ExecuteAsync(cancellationToken).GetAwaiter().GetResult();

        if (!json)
        {
            return Execute(new ConsoleCommandOutput());
        }

        var jsonOutput = new JsonCommandOutput();
        int code;
        using (CommandOutputScope.Begin(jsonOutput))
        {
            code = Execute(new ConsoleCommandOutput());
        }

        jsonOutput.Flush(Console.Out, code);
        return code;
    }

    private static string ReadEnvironmentName(string[] args)
    {
        for (var index = 0; index < args.Length; index++)
        {
            var arg = args[index];
            if (arg.StartsWith("--environment=", StringComparison.OrdinalIgnoreCase) && arg.Length > "--environment=".Length)
            {
                return arg["--environment=".Length..];
            }

            if (arg.Equals("--environment", StringComparison.OrdinalIgnoreCase) && index + 1 < args.Length)
            {
                return args[index + 1];
            }
        }

        var aspnet = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT");
        if (!string.IsNullOrWhiteSpace(aspnet))
        {
            return aspnet;
        }

        var dotnet = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT");
        return string.IsNullOrWhiteSpace(dotnet) ? "Production" : dotnet;
    }

    private static EarlyCommand Classify(string[] args, out bool json)
    {
        json = false;
        string? command = null;
        var versionSwitch = false;
        for (var index = 0; index < args.Length; index++)
        {
            var arg = args[index];
            if (arg == "--")
            {
                return EarlyCommand.None;
            }

            if (arg.StartsWith('-') && arg.Length > 1)
            {
                if (arg is "--help" or "-h" or "-?" or "/?")
                {
                    return EarlyCommand.None;
                }

                if (arg.Equals("--version", StringComparison.OrdinalIgnoreCase))
                {
                    versionSwitch = true;
                    continue;
                }

                var name = arg;
                var equals = arg.IndexOf('=');
                if (equals > 0)
                {
                    name = arg[..equals];
                }

                if (name.Equals("--json", StringComparison.OrdinalIgnoreCase))
                {
                    json = !arg.EndsWith("=false", StringComparison.OrdinalIgnoreCase);
                    continue;
                }

                if (FlagOptions.Contains(arg))
                {
                    continue;
                }

                if (ValueOptions.Contains(name))
                {
                    if (equals < 0)
                    {
                        index++;
                        if (index >= args.Length)
                        {
                            return EarlyCommand.None;
                        }
                    }

                    continue;
                }

                return EarlyCommand.None;
            }

            if (command is not null)
            {
                return EarlyCommand.None;
            }

            command = arg;
        }

        if (versionSwitch && command is null)
        {
            return EarlyCommand.Version;
        }

        if (versionSwitch)
        {
            return EarlyCommand.None;
        }

        if (string.Equals(command, "version", StringComparison.Ordinal))
        {
            return EarlyCommand.Version;
        }

        if (string.Equals(command, "health", StringComparison.Ordinal))
        {
            return EarlyCommand.Health;
        }

        return EarlyCommand.None;
    }

    private enum EarlyCommand
    {
        None,
        Version,
        Health,
        Workers,
    }

    private sealed class StaticHealthOptionsMonitor(HealthOptions value) : IOptionsMonitor<HealthOptions>
    {
        public HealthOptions CurrentValue => value;

        public HealthOptions Get(string? name) => value;

        public IDisposable? OnChange(Action<HealthOptions, string?> listener) => null;
    }
}
