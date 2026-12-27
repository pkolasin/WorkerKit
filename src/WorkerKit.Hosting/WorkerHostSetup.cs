using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Reflection;
using Microsoft.Extensions.Configuration.EnvironmentVariables;
using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Console;
using WorkerKit.Abstractions.Identity;
using WorkerKit.Hosting.Cli;
using WorkerKit.Hosting.Cli.Handlers;
using WorkerKit.Hosting.Configuration;
using WorkerKit.Hosting.DependencyInjection;
using WorkerKit.Hosting.Logging;
using WorkerKit.Hosting.Telemetry;

using WorkerKit.Abstractions.Instances;

namespace WorkerKit.Hosting;

/// <summary>Shared WorkerKit host registration used by <see cref="WorkerHostBuilder"/> and <c>AddWorkerKit</c>.</summary>
internal static class WorkerHostSetup
{
    public static void Apply(
        IHostApplicationBuilder builder,
        string[] args,
        WorkerHostOptions options,
        Action<IHostApplicationBuilder>? configureHost,
        Action<IHostApplicationBuilder>? configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(options);

        var identity = options.Identity ?? AppIdentity.Current;
        var installDir = ResolveContentRoot(builder, options);
        var location = InstanceLocator.Resolve(args, Environment.GetEnvironmentVariable, installDir, identity);
        if (!location.IsDefault)
        {
            AddInstanceJson(builder, location.Directory, ResolveEnvironmentName(builder, options));
        }

        if (builder.Environment.IsDevelopment())
        {
            AddDevelopmentUserSecrets(builder, identity.ApplicationAssembly);
        }

        var instance = InstanceEnvironment.Create(location, installDir, builder.Configuration);
        instance.EnsureDirectories();
        builder.Services.AddSingleton(identity);
        builder.Services.AddSingleton<IInstanceContext>(instance);
        builder.RememberInstance(instance);

        if (options.OperatingSystemIntegration)
        {
            builder.Services.AddWindowsService(service => service.ServiceName = identity.ServiceNameFor(instance.InstanceName));
            builder.Services.AddSystemd();
        }

        var hostOptions = builder.Configuration.GetSection(nameof(HostOptions));
        builder.Services.AddOptions<HostOptions>()
            .Configure(bound => OptionsBinding.Bind(bound, hostOptions));
        builder.Services.AddSingleton<IOptionsChangeTokenSource<HostOptions>>(
            new ConfigurationChangeTokenSource<HostOptions>(hostOptions));

        ConfigureConsoleLogging(builder);
        builder.Services.AddWorkerKitInfrastructure(builder.Configuration, options.HttpHealthListener);
        builder.Services.AddSingleton<ConsoleCommandOutput>();
        builder.Services.AddSingleton<ICommandOutput>(static services =>
            new RoutingCommandOutput(services.GetRequiredService<ConsoleCommandOutput>()));
        builder.Services.AddSingleton<VersionHandler>();
        builder.Services.AddSingleton<CheckConfigHandler>();
        builder.Services.AddSingleton<HealthHandler>();
        builder.Services.AddSingleton<WorkersHandler>();
        builder.Services.AddSingleton<ModulesHandler>();
        if (WorkerModuleCatalog.Find(builder.Services) is not { } moduleCatalog)
        {
            moduleCatalog = new WorkerModuleCatalog();
            builder.Services.AddSingleton(moduleCatalog);
        }

        builder.Services.TryAddSingleton<IWorkerModuleCatalog>(moduleCatalog);

        configureHost?.Invoke(builder);
        configure?.Invoke(builder);
        ConsoleLoggingBuilderExtensions.WrapConsoleLoggerProvider(builder.Services);
        builder.AddWorkerFileLogging();
        if (options.EnableTelemetry)
        {
            builder.AddWorkerDefaults(instance, identity);
        }
    }

    private static string ResolveContentRoot(IHostApplicationBuilder builder, WorkerHostOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.ContentRoot))
        {
            return options.ContentRoot;
        }

        if (!string.IsNullOrWhiteSpace(builder.Environment.ContentRootPath))
        {
            return builder.Environment.ContentRootPath;
        }

        return AppContext.BaseDirectory;
    }

    private static string ResolveEnvironmentName(IHostApplicationBuilder builder, WorkerHostOptions options)
    {
        return string.IsNullOrWhiteSpace(options.EnvironmentName)
            ? builder.Environment.EnvironmentName
            : options.EnvironmentName;
    }

    private static void AddInstanceJson(IHostApplicationBuilder builder, string instanceDirectory, string environmentName)
    {
        Directory.CreateDirectory(instanceDirectory);
        var sources = builder.Configuration.Sources;
        var insertAt = sources.Count;
        for (var index = 0; index < sources.Count; index++)
        {
            if (sources[index] is JsonConfigurationSource { Path: { } path }
                && Path.GetFileName(path).StartsWith("appsettings", StringComparison.OrdinalIgnoreCase))
            {
                insertAt = index + 1;
            }
        }

        var fileProvider = new PhysicalFileProvider(instanceDirectory)
        {
            UsePollingFileWatcher = true,
            UseActivePolling = true,
        };
        builder.Services.AddSingleton(fileProvider);
        builder.Services.AddHostedService<InstanceFileProviderShutdown>();
        var reload = ReloadConfigurationOnChange(builder.Configuration);
        builder.Configuration.AddJsonFile(fileProvider, "appsettings.json", optional: true, reloadOnChange: reload);
        builder.Configuration.AddJsonFile(fileProvider, $"appsettings.{environmentName}.json", optional: true, reloadOnChange: reload);

        var environmentSource = sources[^1];
        var instanceSource = sources[^2];
        sources.RemoveAt(sources.Count - 1);
        sources.RemoveAt(sources.Count - 1);
        sources.Insert(insertAt, instanceSource);
        sources.Insert(insertAt + 1, environmentSource);
    }

    private static void AddDevelopmentUserSecrets(IHostApplicationBuilder builder, Assembly applicationAssembly)
    {
        var sources = builder.Configuration.Sources;
        var insertAt = sources.Count;
        for (var index = 0; index < sources.Count; index++)
        {
            if (sources[index] is EnvironmentVariablesConfigurationSource { Prefix: null or "" })
            {
                insertAt = index;
                break;
            }
        }

        builder.Configuration.AddUserSecrets(
            applicationAssembly,
            optional: true,
            reloadOnChange: ReloadConfigurationOnChange(builder.Configuration));
        if (insertAt >= sources.Count - 1)
        {
            return;
        }

        var secrets = sources[^1];
        sources.RemoveAt(sources.Count - 1);
        sources.Insert(insertAt, secrets);
    }

    private sealed class InstanceFileProviderShutdown : IHostedService, IDisposable
    {
        private readonly PhysicalFileProvider _provider;

        public InstanceFileProviderShutdown(PhysicalFileProvider provider)
        {
            _provider = provider;
        }

        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public void Dispose() => _provider.Dispose();
    }

    private static bool ReloadConfigurationOnChange(IConfiguration configuration)
    {
        return ConfigurationValues.GetBoolean(configuration, "hostBuilder:reloadConfigOnChange", true);
    }

    private static void ConfigureConsoleLogging(IHostApplicationBuilder builder)
    {
        var initiallySuppressed = ConsoleLogRouting.SuppressConsole;
        builder.Services.TryAddSingleton<IConsoleLogControl>(_ => new ConsoleLogControl(initiallySuppressed));

        if (!ConsoleLogRouting.UseStandardError)
        {
            return;
        }

        builder.Services.Configure<ConsoleLoggerOptions>(options =>
            options.LogToStandardErrorThreshold = LogLevel.Trace);
    }
}
