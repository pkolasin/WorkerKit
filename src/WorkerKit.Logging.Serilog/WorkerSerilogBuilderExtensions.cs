using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Console;
using Serilog;
using Serilog.Events;
using Serilog.Formatting.Compact;
using WorkerKit.Abstractions.Options;
using WorkerKit.Hosting;
using WorkerKit.Hosting.Cli;
using WorkerKit.Hosting.Logging;

namespace WorkerKit.Logging.Serilog;

/// <summary>Adds the optional Serilog console and file writers to a WorkerKit host.</summary>
public static class WorkerSerilogBuilderExtensions
{
    /// <summary>
    /// Registers Serilog on every host this application builds.
    /// The callback runs before the built-in file provider, so that provider stays out.
    /// </summary>
    /// <param name="app">Application builder that receives the host callback.</param>
    /// <returns><paramref name="app"/>, so calls can be chained.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="app"/> is null.</exception>
    public static WorkerAppBuilder AddWorkerSerilog(this WorkerAppBuilder app)
        => app.AddWorkerSerilog((Action<IServiceProvider, LoggerConfiguration>?)null);

    /// <summary>
    /// Registers Serilog on every host this application builds and invokes an optional configuration callback.
    /// </summary>
    /// <param name="app">Application builder that receives the host callback.</param>
    /// <param name="configure">
    /// Optional callback invoked after WorkerKit's default enrichers, console/file sinks,
    /// <c>ReadFrom.Configuration</c>, and <c>ReadFrom.Services</c>.
    /// Any user-added console sink must respect <see cref="ConsoleLogRouting.UseStandardError"/> so non-<c>run</c>
    /// commands keep standard output clean (for example, for <c>--json</c> output), and check
    /// <see cref="IConsoleLogControl.IsSuppressed"/> when console logging is suppressed.
    /// </param>
    /// <returns><paramref name="app"/>, so calls can be chained.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="app"/> is null.</exception>
    public static WorkerAppBuilder AddWorkerSerilog(
        this WorkerAppBuilder app,
        Action<LoggerConfiguration>? configure)
    {
        ArgumentNullException.ThrowIfNull(app);
        return configure is null
            ? app.AddWorkerSerilog((Action<IServiceProvider, LoggerConfiguration>?)null)
            : app.AddWorkerSerilog((_, configuration) => configure(configuration));
    }

    /// <summary>
    /// Registers Serilog on every host this application builds and invokes an optional configuration callback
    /// with access to the built <see cref="IServiceProvider"/>.
    /// </summary>
    /// <param name="app">Application builder that receives the host callback.</param>
    /// <param name="configure">
    /// Optional callback invoked after WorkerKit's default enrichers, console/file sinks,
    /// <c>ReadFrom.Configuration</c>, and <c>ReadFrom.Services</c>.
    /// Any user-added console sink must respect <see cref="ConsoleLogRouting.UseStandardError"/> so non-<c>run</c>
    /// commands keep standard output clean (for example, for <c>--json</c> output).
    /// </param>
    /// <returns><paramref name="app"/>, so calls can be chained.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="app"/> is null.</exception>
    public static WorkerAppBuilder AddWorkerSerilog(
        this WorkerAppBuilder app,
        Action<IServiceProvider, LoggerConfiguration>? configure)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.ConfigureHost(builder => builder.AddWorkerSerilog(configure));
    }

    /// <summary>
    /// Replaces the Microsoft.Extensions.Logging console provider and the built-in file provider with Serilog.
    /// OpenTelemetry log export stays owned by the host.
    /// </summary>
    /// <param name="builder">Host builder that receives the Serilog writers.</param>
    /// <returns><paramref name="builder"/>, so calls can be chained.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The builder has no stored instance, or the log directory cannot be created.</exception>
    /// <remarks>
    /// Call this from <c>ConfigureHost</c> or on a builder returned by <see cref="WorkerHostBuilder"/>.
    /// A missing <c>LogFile:Path</c> falls back to <c>logs/worker-.json</c>, <c>LogFile:RetainedFileCount</c> to 14,
    /// and <c>LogFile:FlushIntervalSeconds</c> to 1. <c>LogFile:Enabled</c> defaults to true.
    /// When the <c>Serilog</c> configuration section is absent, the default console sink is attached.
    /// When the section is present, <c>MinimumLevel</c>, <c>Override</c>, and the configured sinks are honored.
    /// <c>run</c> writes the console to standard output. Every other command writes it to standard error,
    /// including a console sink declared in the <c>Serilog</c> section.
    /// </remarks>
    public static IHostApplicationBuilder AddWorkerSerilog(this IHostApplicationBuilder builder)
        => builder.AddWorkerSerilog((Action<IServiceProvider, LoggerConfiguration>?)null);

    /// <summary>
    /// Replaces the Microsoft.Extensions.Logging console provider and the built-in file provider with Serilog,
    /// and invokes an optional configuration callback.
    /// </summary>
    /// <param name="builder">Host builder that receives the Serilog writers.</param>
    /// <param name="configure">
    /// Optional callback invoked after WorkerKit's default enrichers, console/file sinks,
    /// <c>ReadFrom.Configuration</c>, and <c>ReadFrom.Services</c>.
    /// Any user-added console sink must respect <see cref="ConsoleLogRouting.UseStandardError"/> so non-<c>run</c>
    /// commands keep standard output clean (for example, for <c>--json</c> output).
    /// </param>
    /// <returns><paramref name="builder"/>, so calls can be chained.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The builder has no stored instance, or the log directory cannot be created.</exception>
    public static IHostApplicationBuilder AddWorkerSerilog(
        this IHostApplicationBuilder builder,
        Action<LoggerConfiguration>? configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return configure is null
            ? builder.AddWorkerSerilog((Action<IServiceProvider, LoggerConfiguration>?)null)
            : builder.AddWorkerSerilog((_, configuration) => configure(configuration));
    }

    /// <summary>
    /// Replaces the Microsoft.Extensions.Logging console provider and the built-in file provider with Serilog,
    /// and invokes an optional configuration callback with access to the built <see cref="IServiceProvider"/>.
    /// </summary>
    /// <param name="builder">Host builder that receives the Serilog writers.</param>
    /// <param name="configure">
    /// Optional callback invoked after WorkerKit's default enrichers, console/file sinks,
    /// <c>ReadFrom.Configuration</c>, and <c>ReadFrom.Services</c>.
    /// Any user-added console sink must respect <see cref="ConsoleLogRouting.UseStandardError"/> so non-<c>run</c>
    /// commands keep standard output clean (for example, for <c>--json</c> output).
    /// </param>
    /// <returns><paramref name="builder"/>, so calls can be chained.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The builder has no stored instance, or the log directory cannot be created.</exception>
    /// <remarks>
    /// Calling <c>AddWorkerSerilog</c> more than once on the same builder is idempotent: Serilog, the file sink,
    /// and the default console sink are registered once, while every non-null <paramref name="configure"/> callback
    /// runs in registration order.
    /// Any user-added console sink must respect <see cref="ConsoleLogRouting.UseStandardError"/>.
    /// </remarks>
    public static IHostApplicationBuilder AddWorkerSerilog(
        this IHostApplicationBuilder builder,
        Action<IServiceProvider, LoggerConfiguration>? configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (configure is not null)
        {
            builder.Services.AddSingleton(new SerilogConfigureAction(configure));
        }

        if (builder.Services.Any(static descriptor => descriptor.ServiceType == typeof(SerilogLoggingMarker)))
        {
            return builder;
        }

        var instance = builder.GetInstance();
        builder.Services.AddSingleton<SerilogLoggingMarker>();
        builder.RemoveWorkerConsoleLogging();
        builder.RemoveWorkerFileLogging();
        builder.Services.RemoveAll<ILogFileLocation>();
        builder.Services.AddSingleton<ILogFileLocation, SerilogLogFileLocation>();

        if (ConsoleLogRouting.UseStandardError)
        {
            builder.Services.Configure<ConsoleLoggerOptions>(options =>
                options.LogToStandardErrorThreshold = LogLevel.Trace);
        }

        builder.Services.AddSerilog(
            (services, configuration) =>
            {
                // Read configuration here so later ConfigureHost callbacks, including test settings, are visible.
                var appConfiguration = builder.Configuration;
                var fileLogging = appConfiguration.GetValue(LogFileOptions.SectionName + ":Enabled", true);
                var relativePath = appConfiguration.GetValue(LogFileOptions.SectionName + ":Path", "logs/worker-.json")
                    ?? "logs/worker-.json";
                var path = instance.ResolvePath(relativePath);
                var retained = appConfiguration.GetValue(LogFileOptions.SectionName + ":RetainedFileCount", 14);
                var flushSeconds = appConfiguration.GetValue(LogFileOptions.SectionName + ":FlushIntervalSeconds", 1);
                var runOnly = string.Equals(
                    appConfiguration.GetValue(LogFileOptions.SectionName + ":Scope", "All"),
                    "Run",
                    StringComparison.OrdinalIgnoreCase);
                var writeFile = fileLogging && !(runOnly && ConsoleLogRouting.UseStandardError);
                var hasSerilogSection = appConfiguration.GetSection("Serilog").Exists();

                if (ConsoleLogRouting.UseStandardError && hasSerilogSection)
                {
                    PreferConsoleStandardError(appConfiguration);
                }

                if (writeFile)
                {
                    var directory = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(directory))
                    {
                        try
                        {
                            Directory.CreateDirectory(directory);
                        }
                        catch (Exception exception)
                        {
                            throw new InvalidOperationException($"Cannot create log directory '{directory}'.", exception);
                        }
                    }
                }

                configuration
                    .Enrich.FromLogContext()
                    .Enrich.WithProperty("Application", builder.Environment.ApplicationName)
                    .Enrich.WithProperty("Instance", instance.InstanceName);

                if (!hasSerilogSection)
                {
                    configuration.MinimumLevel.Information();
                    var consoleControl = services.GetService<IConsoleLogControl>();
                    var standardErrorFromLevel = ConsoleLogRouting.UseStandardError
                        ? LogEventLevel.Verbose
                        : (LogEventLevel?)null;
                    if (consoleControl is not null)
                    {
                        configuration.WriteTo.Logger(lc => lc
                            .Filter.ByExcluding(_ => consoleControl.IsSuppressed)
                            .WriteTo.Console(standardErrorFromLevel: standardErrorFromLevel));
                    }
                    else
                    {
                        configuration.WriteTo.Console(standardErrorFromLevel: standardErrorFromLevel);
                    }
                }

                if (writeFile)
                {
                    configuration.WriteTo.File(
                        formatter: new RenderedCompactJsonFormatter(),
                        path: path,
                        rollingInterval: RollingInterval.Day,
                        retainedFileCountLimit: retained,
                        shared: true,
                        flushToDiskInterval: TimeSpan.FromSeconds(Math.Max(1, flushSeconds)));
                }

                configuration
                    .ReadFrom.Configuration(appConfiguration)
                    .ReadFrom.Services(services);

                foreach (var action in services.GetServices<SerilogConfigureAction>())
                {
                    action.Configure(services, configuration);
                }
            },
            preserveStaticLogger: false,
            writeToProviders: true);

        builder.Services.AddSingleton<ILogFlusher, SerilogLogFlusher>();
        return builder;
    }


    private static void PreferConsoleStandardError(IConfiguration configuration)
    {
        if (configuration is not IConfigurationBuilder builder)
        {
            return;
        }

        var overrides = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var sink in configuration.GetSection("Serilog:WriteTo").GetChildren())
        {
            if (string.Equals(sink["Name"], "Console", StringComparison.OrdinalIgnoreCase))
            {
                overrides[$"Serilog:WriteTo:{sink.Key}:Args:standardErrorFromLevel"] = "Verbose";
            }
        }

        if (overrides.Count > 0)
        {
            builder.AddInMemoryCollection(overrides);
        }
    }

    private sealed class SerilogLoggingMarker;

    private sealed class SerilogConfigureAction(Action<IServiceProvider, LoggerConfiguration> configure)
    {
        public Action<IServiceProvider, LoggerConfiguration> Configure { get; } = configure;
    }
}
