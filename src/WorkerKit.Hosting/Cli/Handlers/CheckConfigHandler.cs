using WorkerKit.Abstractions.Data;
using WorkerKit.Abstractions.Identity;
using WorkerKit.Abstractions.Instances;
using WorkerKit.Abstractions.Options;
using WorkerKit.Hosting.Health;
using WorkerKit.Hosting.Configuration;
using WorkerKit.Hosting.Logging;
using WorkerKit.Hosting.Telemetry;

namespace WorkerKit.Hosting.Cli.Handlers;

/// <summary>
/// Prints a redacted configuration summary for <c>check-config</c>, or the startup validation failures.
/// </summary>
public sealed class CheckConfigHandler
{
    private readonly IHostEnvironment _environment;
    private readonly IConfiguration _configuration;
    private readonly IServiceProvider _services;
    private readonly ICommandOutput _output;
    private readonly IInstanceContext _instance;
    private readonly WorkerAppIdentity _application;
    private readonly OptionsSectionCatalog _sections;
    private readonly IRedactor _redactor;
    private readonly ILogFileLocation _logFiles;

    /// <summary>Creates a handler from the built host.</summary>
    /// <param name="environment">Host environment whose name and content root are printed.</param>
    /// <param name="configuration">Configuration values printed in the summary.</param>
    /// <param name="services">Provider passed to <see cref="StartupValidation.GetFailures"/>.</param>
    /// <param name="output">Writer for the summary and for validation failures.</param>
    /// <param name="instance">Instance directories printed in the summary.</param>
    /// <param name="application">Application identity used for the telemetry service name.</param>
    /// <param name="sections">Catalog of option sections whose leaf keys are printed.</param>
    /// <param name="redactor">Masks secret fields and removes secret values from the summary.</param>
    /// <param name="logFiles">File writer location. <c>check-config</c> prints its writer name.</param>
    public CheckConfigHandler(
        IHostEnvironment environment,
        IConfiguration configuration,
        IServiceProvider services,
        ICommandOutput output,
        IInstanceContext instance,
        WorkerAppIdentity application,
        OptionsSectionCatalog sections,
        IRedactor redactor,
        ILogFileLocation logFiles)
    {
        _environment = environment;
        _configuration = configuration;
        _services = services;
        _output = output;
        _instance = instance;
        _application = application;
        _sections = sections;
        _redactor = redactor;
        _logFiles = logFiles;
    }

    /// <summary>
    /// Validates startup options. When validation fails, writes each failure and returns <see cref="ExitCodes.Error"/>.
    /// Otherwise writes the environment, instance directories, option keys (secrets masked), telemetry, health endpoints,
    /// and data-store readiness, then returns <see cref="ExitCodes.Success"/>.
    /// JSON mode writes the same facts as one <c>data</c> object instead of text lines.
    /// </summary>
    /// <returns><see cref="ExitCodes.Error"/> when validation fails; otherwise <see cref="ExitCodes.Success"/>.</returns>
    public int Execute()
    {
        var failures = new List<string>();
        failures.AddRange(AgentCommandValidation.Failures(_services));
        failures.AddRange(StartupValidation.GetFailures(_services));
        if (failures.Count > 0)
        {
            _output.WriteError(_redactor.Redact("Configuration is invalid:"));
            foreach (var failure in failures)
            {
                _output.WriteError(_redactor.Redact("  " + failure));
            }

            return ExitCodes.Error;
        }

        var report = BuildReport();
        if (_output.IsJson)
        {
            _output.WriteResult(report, CommandJsonContext.Default.CheckConfigReport, null);
            return ExitCodes.Success;
        }

        WriteText(report);
        return ExitCodes.Success;
    }

    private CheckConfigReport BuildReport()
    {
        var logPath = _configuration[$"{LogFileOptions.SectionName}:Path"] ?? "logs/worker-.json";
        var telemetry = TelemetryIdentity.Create(_configuration, _application, _environment.EnvironmentName, _instance);
        var otlp = _configuration[OtlpLogExportSettings.EndpointKey];
        var listenUrl = _configuration[$"{HealthOptions.SectionName}:ListenUrl"]?.Trim();
        var report = new CheckConfigReport
        {
            Environment = _environment.EnvironmentName,
            ContentRoot = _environment.ContentRootPath,
            Instance = _instance.InstanceName,
            InstallDirectory = _instance.InstallDirectory,
            InstanceDirectory = _instance.InstanceDirectory,
            LogDirectory = _instance.LogDirectory,
            DataDirectory = _instance.DataDirectory,
            TempDirectory = _instance.TempDirectory,
            LogFile = _instance.ResolvePath(logPath),
            TelemetryService = telemetry.ServiceName,
            TelemetryVersion = telemetry.ServiceVersion,
            TelemetryInstance = telemetry.InstanceName,
            OtlpExporter = string.IsNullOrWhiteSpace(otlp) ? "disabled" : otlp.Trim(),
            HealthEndpoints = string.IsNullOrEmpty(listenUrl)
                ? "disabled"
                : listenUrl.TrimEnd('/') + "/ (all), " + listenUrl.TrimEnd('/') + "/live (liveness), " + listenUrl.TrimEnd('/') + "/ready (readiness)",
            HealthFile = HealthReportFile.GetPath(_instance),
            LogWriter = _logFiles.IsEnabled ? _logFiles.Writer : "none",
        };

        foreach (var key in _sections.LeafKeys(_configuration))
        {
            report.Settings[key] = Display(key);
        }

        report.Notes.AddRange(DataNotes());
        return report;
    }

    private void WriteText(CheckConfigReport report)
    {
        _output.WriteLine("Configuration is valid.");
        _output.WriteLine($"Environment: {report.Environment}");
        _output.WriteLine($"Content root: {report.ContentRoot}");
        _output.WriteLine($"Instance: {report.Instance}");
        _output.WriteLine($"Install directory: {report.InstallDirectory}");
        _output.WriteLine($"Instance directory: {report.InstanceDirectory}");
        _output.WriteLine($"Log directory: {report.LogDirectory}");
        _output.WriteLine($"Data directory: {report.DataDirectory}");
        _output.WriteLine($"Temp directory: {report.TempDirectory}");
        _output.WriteLine($"Log file: {report.LogFile}");
        _output.WriteLine($"Log writer: {report.LogWriter}");
        foreach (var (key, value) in report.Settings)
        {
            _output.WriteLine($"{key} = {value}");
        }

        _output.WriteLine($"Telemetry service: {report.TelemetryService}");
        _output.WriteLine($"Telemetry version: {report.TelemetryVersion}");
        _output.WriteLine($"Telemetry instance: {report.TelemetryInstance}");
        _output.WriteLine(report.OtlpExporter == "disabled"
            ? "OTLP exporter: disabled"
            : $"OTLP exporter: {report.OtlpExporter}");
        _output.WriteLine(report.HealthEndpoints == "disabled"
            ? "Health endpoints: disabled"
            : $"Health endpoints: {report.HealthEndpoints}");
        _output.WriteLine($"Health file: {report.HealthFile}");
        foreach (var note in report.Notes)
        {
            _output.WriteLine(note);
        }
    }

    private string Display(string key)
    {
        var value = _configuration[key];
        if (_redactor.IsSecretKey(key))
        {
            return _redactor.Mask(value);
        }

        if (string.IsNullOrEmpty(value))
        {
            return "(empty)";
        }

        return _redactor.Redact(value);
    }

    private List<string> DataNotes()
    {
        var provider = _configuration[$"{DataOptions.SectionName}:Provider"]?.Trim() ?? "";
        if (provider.Equals(DataOptions.CustomProvider, StringComparison.OrdinalIgnoreCase))
        {
            return
            [
                "Data:Provider is Custom. Register IDbConnectionFactory from ConfigureHost.",
                "Data store readiness: /ready runs SELECT 1 through IDbConnectionFactory.",
            ];
        }

        if (provider.Equals(DataOptions.SqlServerProvider, StringComparison.OrdinalIgnoreCase)
            || provider.Equals(DataOptions.PostgreSqlProvider, StringComparison.OrdinalIgnoreCase)
            || provider.Equals("Postgres", StringComparison.OrdinalIgnoreCase)
            || provider.Equals(DataOptions.SqliteProvider, StringComparison.OrdinalIgnoreCase)
            || provider.Equals("SQLite", StringComparison.OrdinalIgnoreCase))
        {
            return
            [
                $"Data:Provider is {provider}. Call the matching AddWorkerKitSqlServer, AddWorkerKitPostgreSql, or AddWorkerKitSqlite method so the dialect and IDbConnectionFactory are resolved from this value.",
                "Data store readiness: /ready runs SELECT 1 through IDbConnectionFactory.",
            ];
        }

        return [$"Data store readiness: not configured ({DataOptions.SectionName}:Provider is None)."];
    }
}
