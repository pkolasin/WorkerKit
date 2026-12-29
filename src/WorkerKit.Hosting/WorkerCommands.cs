using System.Runtime.ExceptionServices;
using System.Diagnostics.CodeAnalysis;
using WorkerKit.Abstractions.Commands;
using WorkerKit.Abstractions.Identity;
using WorkerKit.Hosting.Cli;
using WorkerKit.Hosting.Cli.Commands;

namespace WorkerKit.Hosting;

/// <summary>
/// Command catalog. Built-in commands are <c>run</c> (also the default with no command), <c>check-config</c>,
/// <c>health</c>, <c>modules</c>, <c>version</c>, and <c>help</c>, plus recursive <c>--instance</c>, <c>--instance-dir</c>, <c>--telemetry</c>, and <c>--json</c>.
/// Connector commands are added with <see cref="Add{TCommand}"/> and <see cref="AddGroup(string, string, Action{WorkerCommandGroup})"/>.
/// <see cref="WorkerAppBuilder"/> exposes this object as <c>Commands</c>.
/// </summary>
public sealed class WorkerCommands
{
    private static readonly string[] AspNetCoreHostSettings = ["--environment", "--contentRoot", "--applicationName"];

    internal static readonly string[] BuiltInNames = ["run", "check-config", "health", "workers", "modules", "version", "help"];

    /// <summary>
    /// Grace period given to non-<c>run</c> CLI commands after SIGTERM or Ctrl+C before
    /// <c>System.CommandLine</c> terminates the invocation (exit code 143 for SIGTERM, 130 for SIGINT).
    /// </summary>
    internal static readonly TimeSpan CliCommandTerminationTimeout = TimeSpan.FromSeconds(30);

    private readonly string[] _args;
    private readonly WorkerHostPlan _plan;
    private readonly WorkerCommandCatalog _catalog = new();
    private readonly WorkerModuleCatalog _modules = new();
    private readonly List<Command> _added = [];
    private readonly Dictionary<string, WorkerCommandGroup> _rootGroups = new(StringComparer.Ordinal);
    private readonly HashSet<string> _rootNames = new(BuiltInNames, StringComparer.Ordinal);
    private readonly Option<bool> _telemetry = new("--telemetry")
    {
        Description = "Record traces and metrics for this connector command. Ignored by run, check-config, health, help, and version.",
        Recursive = true,
    };
    private readonly Option<bool> _json = new("--json")
    {
        Description = "Write one JSON document to standard output. Ignored by run.",
        Recursive = true,
    };
    private RootCommand? _root;
    private Command? _runCommand;

    private WorkerCommands(string[] args, WorkerAppIdentity? identity)
    {
        _args = args;
        _plan = new WorkerHostPlan(args, identity);
        _plan.UseModules(_modules);
        _catalog.Add(BuiltInCommandRegistrations.Version(_plan));
        _catalog.Add(BuiltInCommandRegistrations.CheckConfig(_plan));
        _catalog.Add(BuiltInCommandRegistrations.Health(_plan));
        _catalog.Add(BuiltInCommandRegistrations.Workers(_plan));
        _catalog.Add(BuiltInCommandRegistrations.WorkerControl(_plan, "restart", "Restart a running, paused, or faulted worker over local IPC.", WorkerKit.Abstractions.Workers.WorkerControlAction.Restart));
        _catalog.Add(BuiltInCommandRegistrations.WorkerControl(_plan, "pause", "Request a cooperative pause for a running worker over local IPC.", WorkerKit.Abstractions.Workers.WorkerControlAction.Pause));
        _catalog.Add(BuiltInCommandRegistrations.WorkerControl(_plan, "resume", "Resume a paused worker over local IPC.", WorkerKit.Abstractions.Workers.WorkerControlAction.Resume));
        _catalog.Add(BuiltInCommandRegistrations.WorkerControl(_plan, "stop", "Stop a worker while keeping it registered so it can be started again.", WorkerKit.Abstractions.Workers.WorkerControlAction.Stop));
        _catalog.Add(BuiltInCommandRegistrations.WorkerControl(_plan, "start", "Start a stopped or faulted worker over local IPC.", WorkerKit.Abstractions.Workers.WorkerControlAction.Start));
        _catalog.Add(BuiltInCommandRegistrations.Modules(_plan));
        _plan.Add(builder => builder.Services.AddSingleton(_catalog));
    }

    /// <summary>
    /// Commands and groups added so far, plus the built-in <c>version</c>, <c>check-config</c>, and <c>health</c> diagnostics.
    /// <c>run</c> and <c>help</c> stay on the CLI tree and are not part of this catalog.
    /// </summary>
    public WorkerCommandCatalog Catalog => _catalog;

    /// <summary>Creates an empty catalog. Built-in commands are added when the tree is built.</summary>
    /// <param name="args">Arguments stored for the host when a command builds one.</param>
    /// <param name="identity">Application identity. When null, commands that need an identity use <see cref="AppIdentity.Current"/>.</param>
    /// <returns>The catalog.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="args"/> is null.</exception>
    public static WorkerCommands Create(string[] args, WorkerAppIdentity? identity = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        return new WorkerCommands(args, identity);
    }

    /// <summary>
    /// Attaches this command catalog to an existing <see cref="IHostApplicationBuilder"/>.
    /// Existing and subsequent command service registrations and <see cref="ConfigureHost"/> callbacks are
    /// applied immediately to <paramref name="builder"/> so commands can run against the built host via
    /// <see cref="RunAsync"/>.
    /// </summary>
    /// <param name="builder">Host application builder that receives command service registrations.</param>
    /// <returns>This catalog.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The command tree has already been built.</exception>
    public WorkerCommands AttachHostBuilder(IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        EnsureOpen();
        _plan.AttachBuilder(builder);
        WorkerCommandConfiguratorState.GetOrCreate(builder.Services).Attach(this);
        return this;
    }

    /// <summary>
    /// Records a host callback. It runs only when a command builds the host, after framework services
    /// and in registration order. <see cref="WorkerAppBuilder.ConfigureHost"/> calls this method.
    /// A package that adds a command uses it to register the services that command needs.
    /// </summary>
    /// <param name="configure">Callback invoked when a command builds the host.</param>
    /// <returns>This catalog.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="configure"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The command tree has already been built.</exception>
    public WorkerCommands ConfigureHost(Action<IHostApplicationBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        EnsureOpen();
        _plan.Add(configure);
        return this;
    }

    internal WorkerModuleCatalog Modules => _modules;

    internal void ApplyHost(IHostApplicationBuilder builder)
    {
        WorkerCommandConfiguratorState.MarkCommandSelectedBeforeBuild(builder.Services);
        WorkerModuleCatalog.Attach(builder.Services, _modules);
        _plan.Apply(builder);
    }

    internal void UseOperatingSystemIntegration(bool enabled) => _plan.OperatingSystemIntegration = enabled;

    internal bool HasCustomHostFactory => _plan.HasCustomHostFactory;

    internal void UseHostBuilder<TBuilder, THost>(
        Func<string[], TBuilder> createBuilder,
        Func<TBuilder, THost> buildHost,
        Action<WorkerHostOptions>? configureOptions,
        Action<THost>? configureRunHost)
        where TBuilder : IHostApplicationBuilder
        where THost : IHost
    {
        EnsureOpen();
        _plan.SetHostFactory(createBuilder, buildHost, configureOptions, configureRunHost);
    }

    /// <summary>Adds <typeparamref name="TCommand"/> at the root.</summary>
    /// <typeparam name="TCommand">Command type. Its <see cref="IWorkerCommand.Spec"/> supplies the name and symbols.</typeparam>
    /// <returns>This catalog.</returns>
    /// <remarks>
    /// The command name and its aliases cannot be <c>run</c>, <c>check-config</c>, <c>health</c>, <c>modules</c>, <c>version</c>, or <c>help</c>.
    /// Telemetry for the command is on when <see cref="IWorkerCommand.EnableTelemetry"/> is true or the caller passes <c>--telemetry</c>.
    /// </remarks>
    public WorkerCommands Add<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TCommand>()
        where TCommand : class, IWorkerCommand
    {
        EnsureOpen();
        var command = WorkerCommandBinding.Bind<TCommand>(_args, _telemetry, _json, _plan, [], out var registration);
        WorkerCommandNames.Reserve(_rootNames, command, builtIn: true);
        _catalog.Add(registration);
        _added.Add(command);
        return this;
    }

    /// <summary>Adds a root group and runs <paramref name="configure"/> before the group is attached.</summary>
    /// <param name="name">Group name.</param>
    /// <param name="description">Group description.</param>
    /// <param name="configure">Callback that adds commands to the group.</param>
    /// <returns>This catalog.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="configure"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> or <paramref name="description"/> is empty or white space.</exception>
    /// <exception cref="InvalidOperationException">
    /// The command tree has already been built, <paramref name="name"/> is a built-in command,
    /// or a root command or alias already uses <paramref name="name"/>.
    /// </exception>
    /// <remarks>
    /// The group name cannot be <c>run</c>, <c>check-config</c>, <c>health</c>, <c>modules</c>, <c>version</c>, or <c>help</c>.
    /// When a root group with the same name was already added, the existing group is reopened and
    /// <paramref name="configure"/> adds to it. See <see cref="AddGroup(string, Action{WorkerCommandGroup})"/>.
    /// </remarks>
    public WorkerCommands AddGroup(string name, string description, Action<WorkerCommandGroup> configure)
    {
        return AddGroupCore(name, description, configure, requireDescription: true);
    }

    /// <summary>
    /// Adds a root group without a description, or reopens the root group with that name, and runs
    /// <paramref name="configure"/> on it.
    /// </summary>
    /// <param name="name">Group name.</param>
    /// <param name="configure">Callback that adds commands to the group.</param>
    /// <returns>This catalog.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="configure"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty or white space.</exception>
    /// <exception cref="InvalidOperationException">
    /// The command tree has already been built, <paramref name="name"/> is a built-in command,
    /// or a root command or alias already uses <paramref name="name"/>.
    /// </exception>
    /// <remarks>
    /// Calling <c>AddGroup</c> again with the name of an existing root group merges into that group instead of failing.
    /// Commands and nested groups from every call end up under the same group, in call order.
    /// The first non-empty description wins: a later call with a description fills in a group that has none,
    /// and never replaces a description that is already set.
    /// A leaf command or alias with the same name as the group still fails, and so does a duplicate leaf command inside the group.
    /// </remarks>
    public WorkerCommands AddGroup(string name, Action<WorkerCommandGroup> configure)
    {
        return AddGroupCore(name, description: null, configure, requireDescription: false);
    }

    private WorkerCommands AddGroupCore(
        string name,
        string? description,
        Action<WorkerCommandGroup> configure,
        bool requireDescription)
    {
        ArgumentNullException.ThrowIfNull(configure);
        EnsureOpen();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (requireDescription)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(description);
        }

        if (_rootGroups.TryGetValue(name, out var existing))
        {
            if (string.IsNullOrWhiteSpace(existing.Command.Description) && !string.IsNullOrWhiteSpace(description))
            {
                existing.Command.Description = description;
                _catalog.SetGroupDescription([name], description);
            }

            configure(existing);
            return this;
        }

        if (WorkerCommandNames.IsBuiltIn(name))
        {
            throw new InvalidOperationException(WorkerCommandNames.BuiltInCollision(name));
        }

        var group = WorkerCommandNames.CreateGroup(name, description, requireDescription);
        WorkerCommandNames.Reserve(_rootNames, group, builtIn: true);
        _catalog.AddGroup([], name, description ?? "");
        var wrapper = new WorkerCommandGroup(group, [name], _args, _telemetry, _json, _plan, _catalog);
        _rootGroups.Add(name, wrapper);
        configure(wrapper);
        _added.Add(group);
        return this;
    }

    /// <summary>
    /// Builds the root command, including <c>run</c>, <c>check-config</c>, <c>health</c>, <c>modules</c>, <c>version</c>, <c>help</c>, and the commands added so far.
    /// A second call returns the same command.
    /// </summary>
    /// <returns>The root command. With no command, it runs the host.</returns>
    /// <remarks>
    /// <c>--instance-dir</c>, <c>--instance</c>, <c>--telemetry</c>, and <c>--json</c> are recursive on the root.
    /// <c>run</c> records telemetry on every invocation and ignores <c>--json</c>.
    /// <c>check-config</c>, <c>health</c>, <c>help</c>, and <c>version</c> ignore <c>--telemetry</c>.
    /// <c>--json</c> writes one document for those commands and for connector commands.
    /// </remarks>
    public RootCommand Build()
    {
        if (_root is not null)
        {
            return _root;
        }

        var identity = _plan.Identity ?? AppIdentity.Current;
        var root = new RootCommand("Worker host for data connectors. With no command, starts the host.");
        // Recursive so every command accepts the options and help lists them. The original args are still
        // forwarded to the generic host, which turns them into the harmless keys "instance-dir" and "instance".
        root.Add(new Option<string>("--instance-dir")
        {
            Description = "Instance directory (configuration, logs, and data). Overrides " + identity.InstanceDirectoryVariable + ".",
            Recursive = true,
        });
        root.Add(new Option<string>("--instance")
        {
            Description = "Instance name. With no --instance-dir, the directory is " + identity.InstancesRootVariable + "/<name>.",
            Recursive = true,
        });
        root.Add(_telemetry);
        root.Add(_json);
        // ASP.NET Core host settings. WebApplicationFactory<TEntryPoint> passes them to the entry point,
        // and WebApplication.CreateBuilder has already consumed them before CLI dispatch.
        foreach (var hostSetting in AspNetCoreHostSettings)
        {
            root.Add(new Option<string>(hostSetting)
            {
                Hidden = true,
                Recursive = true,
            });
        }
        var runCommand = RunCommand.Create(_plan);
        root.Add(runCommand);
        root.Add(CheckConfigCommand.Create(_plan, _json));
        root.Add(HealthCommand.Create(_plan, _json));
        root.Add(WorkersCommand.Create(_plan, _json));
        root.Add(ModulesCommand.Create(_plan, _json));
        root.Add(VersionCommand.Create(_plan.Identity, _json));
        foreach (var command in _added)
        {
            root.Add(command);
        }

        root.Add(HelpCommand.Create(() => root, identity, _json));
        root.SetAction((_, cancellationToken) => RunCommand.ExecuteAsync(_plan, cancellationToken));
        SensitiveHelp.Wrap(root, _catalog);
        _runCommand = runCommand;
        _root = root;
        return root;
    }

    /// <summary>
    /// Parses <paramref name="args"/> and executes the selected command against an already-built <paramref name="host"/>.
    /// </summary>
    /// <remarks>
    /// For <c>run</c> (including bare invocation), <c>System.CommandLine</c>'s termination timeout is disabled so the host
    /// lifetime owns <c>SIGTERM</c>/<c>Ctrl+C</c> and honors the full <c>HostOptions:ShutdownTimeout</c>, pipeline drain,
    /// and telemetry/log flush. Other CLI commands receive a 30-second grace period after <c>SIGTERM</c>/<c>Ctrl+C</c>
    /// before termination (exit code 143/130).
    /// </remarks>
    /// <param name="host">
    /// Built host whose services are used by commands and which is started when <c>run</c> (or no command) is selected.
    /// The caller remains responsible for disposing <paramref name="host"/>.
    /// </param>
    /// <param name="args">Command-line arguments to parse.</param>
    /// <param name="cancellationToken">Token passed to command invocation.</param>
    /// <returns>The command's exit code.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="host"/> or <paramref name="args"/> is <see langword="null"/>.</exception>
    public async Task<int> RunAsync(IHost host, string[] args, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(args);
        _plan.SetPrebuiltHost(host);
        HostAbortSignal.Begin();
        try
        {
            var parseResult = Parse(args);
            var exitCode = await parseResult
                .InvokeAsync(CreateInvocationConfiguration(parseResult), cancellationToken)
                .ConfigureAwait(false);
            if (HostAbortSignal.IsAborted)
            {
                // WebApplicationFactory<TEntryPoint> expects HostAbortedException to escape the entry point.
                throw new HostAbortedException();
            }

            if (HostAbortSignal.Failure is { } failure)
            {
                // WebApplicationFactory<TEntryPoint> surfaces the startup exception to the test.
                ExceptionDispatchInfo.Throw(failure);
            }

            return exitCode;
        }
        finally
        {
            HostAbortSignal.End();
            _plan.ClearPrebuiltHost();
        }
    }

    internal bool IsRunCommand(ParseResult parseResult)
    {
        ArgumentNullException.ThrowIfNull(parseResult);
        var selected = parseResult.CommandResult.Command;
        return ReferenceEquals(selected, _root) || ReferenceEquals(selected, _runCommand);
    }

    internal InvocationConfiguration CreateInvocationConfiguration(ParseResult parseResult)
    {
        ArgumentNullException.ThrowIfNull(parseResult);
        return new InvocationConfiguration
        {
            // For `run` (and bare invocation), disable System.CommandLine's 2-second ProcessTerminationHandler
            // so the host's IHostLifetime (ConsoleLifetime, WindowsServiceLifetime, or SystemdLifetime) owns
            // SIGTERM/SIGINT/Ctrl+C and honors the full HostOptions.ShutdownTimeout, two-phase pipeline drain,
            // and telemetry/log flush. For other CLI commands (where host.RunAsync is not running), give a
            // bounded grace period so cleanup can finish without hanging forever if a command ignores cancellation.
            ProcessTerminationTimeout = IsRunCommand(parseResult) ? null : CliCommandTerminationTimeout,
        };
    }

    /// <summary>Builds the tree and parses <paramref name="args"/>.</summary>
    /// <param name="args">Arguments to parse.</param>
    /// <returns>The parse result.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="args"/> is null.</exception>
    public ParseResult Parse(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var root = Build();
        return root.Parse(CliArgumentNormalizer.Normalize(root, args, IsPrebuiltTestServer()));
    }

    private bool IsPrebuiltTestServer() =>
        _plan.PrebuiltHost is { } host && RunCommand.IsAspNetCoreTestServer(host.Services);

    private void EnsureOpen()
    {
        if (_root is not null)
        {
            throw new InvalidOperationException("Commands cannot be added after the command tree is built.");
        }
    }
}
