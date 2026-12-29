using WorkerKit.Abstractions.Identity;

namespace WorkerKit.Hosting;

/// <summary>
/// Collected host delegates and identity. Creating the plan does not load configuration or build a host.
/// The chosen command applies the delegates when it creates the host.
/// </summary>
internal sealed class WorkerHostPlan
{
    private readonly List<Action<IHostApplicationBuilder>> _configure = [];
    private Func<bool, bool, IHost>? _customHostFactory;
    private WorkerModuleCatalog? _modules;
    private IHost? _prebuiltHost;
    private IHostApplicationBuilder? _liveBuilder;

    public WorkerHostPlan(string[] args, WorkerAppIdentity? identity)
    {
        Args = args;
        Identity = identity;
    }

    public string[] Args { get; }

    public WorkerAppIdentity? Identity { get; }

    /// <summary>When false, command hosts skip Windows Service and systemd registration. Production leaves this true.</summary>
    public bool OperatingSystemIntegration { get; set; } = true;

    public bool HasConfiguration => _configure.Count > 0;

    public bool HasCustomHostFactory => _customHostFactory is not null;

    internal IHost? PrebuiltHost => _prebuiltHost;

    internal void SetPrebuiltHost(IHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        _prebuiltHost = host;
    }

    internal void ClearPrebuiltHost() => _prebuiltHost = null;

    internal void UseModules(WorkerModuleCatalog modules) => _modules = modules;

    internal void AttachBuilder(IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        _liveBuilder = builder;
        foreach (var configure in _configure)
        {
            configure(builder);
        }
    }

    public void Add(Action<IHostApplicationBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        _configure.Add(configure);
        if (_liveBuilder is not null)
        {
            configure(_liveBuilder);
        }
    }

    public void Apply(IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        foreach (var configure in _configure)
        {
            configure(builder);
        }
    }

    public void SetHostFactory<TBuilder, THost>(
        Func<string[], TBuilder> createBuilder,
        Func<TBuilder, THost> buildHost,
        Action<WorkerHostOptions>? configureOptions,
        Action<THost>? configureRunHost)
        where TBuilder : IHostApplicationBuilder
        where THost : IHost
    {
        ArgumentNullException.ThrowIfNull(createBuilder);
        ArgumentNullException.ThrowIfNull(buildHost);

        _customHostFactory = (enableTelemetry, forRun) =>
        {
            var options = new WorkerHostOptions
            {
                EnableTelemetry = enableTelemetry,
                Identity = Identity,
                OperatingSystemIntegration = OperatingSystemIntegration,
                HttpHealthListener = true,
            };
            configureOptions?.Invoke(options);

            var builder = createBuilder(Args)
                ?? throw new InvalidOperationException("The createBuilder delegate returned null.");
            if (_modules is not null)
            {
                WorkerModuleCatalog.Attach(builder.Services, _modules);
            }

            WorkerCommandConfiguratorState.MarkCommandSelectedBeforeBuild(builder.Services);
            WorkerHostSetup.Apply(
                builder,
                Args,
                options,
                HasConfiguration ? Apply : null,
                configure: null);

            var host = buildHost(builder)
                ?? throw new InvalidOperationException("The buildHost delegate returned null.");
            if (forRun && configureRunHost is not null)
            {
                try
                {
                    configureRunHost(host);
                }
                catch
                {
                    host.Dispose();
                    throw;
                }
            }

            return host;
        };
    }

    private void ApplyModulesAndConfiguration(IHostApplicationBuilder builder)
    {
        if (_modules is not null)
        {
            WorkerModuleCatalog.Attach(builder.Services, _modules);
        }

        if (HasConfiguration)
        {
            Apply(builder);
        }
    }

    public IHost BuildHost(bool enableTelemetry, bool forRun)
    {
        if (_customHostFactory is not null)
        {
            return _customHostFactory(enableTelemetry, forRun);
        }

        return WorkerHostBuilder.Create(
            Args,
            enableTelemetry: enableTelemetry,
            identity: Identity,
            configureHost: ApplyModulesAndConfiguration,
            operatingSystemIntegration: OperatingSystemIntegration).Build();
    }
}
