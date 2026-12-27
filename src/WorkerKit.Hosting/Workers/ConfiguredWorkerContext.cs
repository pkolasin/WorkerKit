namespace WorkerKit.Hosting.Workers;

/// <summary>
/// Context passed to a registered worker type factory when <see cref="ConfiguredWorkerHost"/> creates a configured worker instance.
/// </summary>
public sealed class ConfiguredWorkerContext
{
    /// <summary>Creates a configured worker context.</summary>
    /// <param name="name">Unique instance name (the configuration key under <c>Workers:Instances</c>).</param>
    /// <param name="type">Configured worker type name.</param>
    /// <param name="configuration">Configuration section for this worker instance.</param>
    /// <param name="services">Root application service provider.</param>
    /// <param name="loggerFactory">Logger factory.</param>
    public ConfiguredWorkerContext(
        string name,
        string type,
        IConfigurationSection configuration,
        IServiceProvider services,
        ILoggerFactory loggerFactory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(loggerFactory);

        Name = name;
        Type = type;
        Configuration = configuration;
        Services = services;
        LoggerFactory = loggerFactory;
    }

    /// <summary>Unique instance name used as the worker name.</summary>
    public string Name { get; }

    /// <summary>Registered worker type name.</summary>
    public string Type { get; }

    /// <summary>Configuration section for this specific worker instance.</summary>
    public IConfigurationSection Configuration { get; }

    /// <summary>Application service provider.</summary>
    public IServiceProvider Services { get; }

    /// <summary>Logger factory.</summary>
    public ILoggerFactory LoggerFactory { get; }
}
