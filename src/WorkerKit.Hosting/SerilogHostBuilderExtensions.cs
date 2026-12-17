using Microsoft.Extensions.Logging.Console;
using Serilog;
using Serilog.Events;
using Serilog.Formatting.Compact;
using Serilog.Sinks.OpenTelemetry;
using WorkerKit.Abstractions.Identity;
using WorkerKit.Hosting.Cli;
using WorkerKit.Hosting.Telemetry;

using WorkerKit.Abstractions.Instances;
using WorkerKit.Abstractions.Options;
namespace WorkerKit.Hosting;

/// <summary>Adds the worker Serilog pipeline to a host builder.</summary>
public static class SerilogHostBuilderExtensions
{
    /// <summary>
    /// Console sink and log levels come from the Serilog configuration section.
    /// The rolling file is attached here so a relative <c>LogFile:Path</c> is rooted at the instance directory
    /// (Windows services otherwise start in System32, and the content root is the install directory).
    /// When <paramref name="enableTelemetry"/> is set and <c>OTEL_EXPORTER_OTLP_ENDPOINT</c> is configured,
    /// the same logger also exports OTLP with the trace and metric resource attributes.
    /// </summary>
    /// <param name="builder">Host builder whose logging is configured.</param>
    /// <param name="instance">Instance used to resolve a relative log path and to name the log events.</param>
    /// <param name="enableTelemetry">When true, OTLP log export is added if export settings are present.</param>
    /// <param name="application">Application identity for OTLP resource attributes. When null, the host application name is used.</param>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> or <paramref name="instance"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The log directory cannot be created.</exception>
    /// <remarks>
    /// A missing <c>LogFile:Path</c> falls back to <c>logs/worker-.json</c>, <c>LogFile:RetainedFileCount</c> to 14,
    /// and <c>LogFile:FlushIntervalSeconds</c> to 1. <c>LogFile:Enabled</c> defaults to true.
    /// When it is false, the rolling file sink is not added. The file sink flushes at least once per second.
    /// OTLP export is skipped when <paramref name="enableTelemetry"/> is false or
    /// <see cref="OtlpLogExportSettings.FromConfiguration"/> returns null.
    /// <c>run</c> writes the console sink to standard output. Every other command writes it to standard error,
    /// including a console sink declared in the Serilog configuration section, so standard output stays the command result.
    /// </remarks>
    public static void AddWorkerSerilog(
        this IHostApplicationBuilder builder,
        IInstanceContext instance,
        bool enableTelemetry,
        WorkerAppIdentity? application = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(instance);
        var fileLogging = builder.Configuration.GetValue(LogFileOptions.SectionName + ":Enabled", true);
        var relativePath = builder.Configuration.GetValue(LogFileOptions.SectionName + ":Path", "logs/worker-.json")
            ?? "logs/worker-.json";
        var path = fileLogging ? instance.ResolvePath(relativePath) : "";
        var directory = fileLogging ? Path.GetDirectoryName(path) : null;
        if (fileLogging && !string.IsNullOrEmpty(directory))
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

        var retained = builder.Configuration.GetValue(LogFileOptions.SectionName + ":RetainedFileCount", 14);
        var flushSeconds = builder.Configuration.GetValue(LogFileOptions.SectionName + ":FlushIntervalSeconds", 1);
        var hasSerilogSection = builder.Configuration.GetSection("Serilog").Exists();
        if (ConsoleLogRouting.UseStandardError)
        {
            // The generic host console provider is separate from the Serilog sink. Both must leave standard output free.
            builder.Services.Configure<ConsoleLoggerOptions>(options =>
                options.LogToStandardErrorThreshold = LogLevel.Trace);
        }

        builder.Services.AddSerilog((services, configuration) =>
        {
            configuration
                .Enrich.FromLogContext()
                .Enrich.WithProperty("Application", builder.Environment.ApplicationName)
                .Enrich.WithProperty("Instance", instance.InstanceName);

            if (!hasSerilogSection)
            {
                configuration.MinimumLevel.Information();
                if (ConsoleLogRouting.UseStandardError)
                {
                    configuration.WriteTo.Console(standardErrorFromLevel: LogEventLevel.Verbose);
                }
                else
                {
                    configuration.WriteTo.Console();
                }
            }
            else if (ConsoleLogRouting.UseStandardError)
            {
                PreferConsoleStandardError(builder.Configuration);
            }

            if (fileLogging)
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
                .ReadFrom.Configuration(builder.Configuration)
                .ReadFrom.Services(services);

            if (!enableTelemetry)
            {
                return;
            }

            var settings = OtlpLogExportSettings.FromConfiguration(builder.Configuration);
            if (settings is null)
            {
                return;
            }

            var identity = application is null
                ? TelemetryIdentity.Create(
                    builder.Configuration,
                    builder.Environment.ApplicationName,
                    builder.Environment.EnvironmentName,
                    instance)
                : TelemetryIdentity.Create(
                    builder.Configuration,
                    application,
                    builder.Environment.EnvironmentName,
                    instance);
            configuration.WriteTo.OpenTelemetry(options =>
            {
                options.Endpoint = settings.Endpoint;
                if (settings.LogsEndpoint is not null)
                {
                    options.LogsEndpoint = settings.LogsEndpoint;
                }

                options.Protocol = settings.Protocol == OtlpProtocolKind.HttpProtobuf
                    ? OtlpProtocol.HttpProtobuf
                    : OtlpProtocol.Grpc;
                options.Headers = new Dictionary<string, string>(settings.Headers);
                options.ResourceAttributes = identity.ToSerilogAttributes();
                options.OnBeginSuppressInstrumentation = TelemetryExportSuppression.Begin;
            });
        });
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
}
