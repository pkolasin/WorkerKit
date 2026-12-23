using WorkerKit.Abstractions.Identity;

namespace WorkerKit.Hosting.Cli.Help;

/// <summary>
/// Hand-written tail of the CLI reference. These switches are not options on the command tree:
/// <c>run</c> and <c>check-config</c> forward unmatched tokens to the generic host.
/// </summary>
public static class HostConfigurationNotes
{
    /// <summary>Section title written after the command tree. The value is <c>Host configuration overrides</c>.</summary>
    public const string Heading = "Host configuration overrides";

    /// <summary>
    /// Returns the host-override notes for <paramref name="identity"/>, including instance variables and the telemetry opt-in.
    /// </summary>
    /// <param name="identity">Identity whose name and instance variable names are inserted into the notes.</param>
    /// <returns>The notes text.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="identity"/> is null.</exception>
    public static string For(WorkerAppIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        const string success = """{"ok":true,"data":...}""";
        const string failure = """{"ok":false,"error":{"code":"...","message":"..."}}""";
        return $"""
            `run` and `check-config` leave unmatched tokens in place (`TreatUnmatchedTokensAsErrors` is false) and pass the original arguments to the generic host. Those overrides are not options in the tree above.

            - `--Section:Key value` sets a configuration key. Example: `--Worker:PollIntervalSeconds 30`.
            - `Section__Key` is the environment-variable form. Example: `Worker__PollIntervalSeconds=30`.
            - `--environment <name>` selects the host environment. `DOTNET_ENVIRONMENT` (and `ASPNETCORE_ENVIRONMENT` for ASP.NET Core hosts) is the same setting. An instance `appsettings.json` cannot set it.
            - `OTEL_SERVICE_NAME` sets the OpenTelemetry service name. When it is empty, `service.name` from `OTEL_RESOURCE_ATTRIBUTES` is used, then `Telemetry:ServiceName`. The default is `{identity.Name}`. `service.instance.id` stays the instance name. `OTEL_RESOURCE_ATTRIBUTES` is a comma-separated list of `key=value` pairs, with values percent-decoded. It adds attributes and does not replace `service.version`, `service.instance.id`, `host.name`, `deployment.environment.name`, or `workerkit.version`.
            - `OTEL_EXPORTER_OTLP_ENDPOINT` turns on the OTLP exporter. With it unset, telemetry still records traces and metrics in process and does not export them. `OTEL_EXPORTER_OTLP_PROTOCOL` is `grpc` (the default) or `http/protobuf`. `OTEL_EXPORTER_OTLP_HEADERS` is a comma-separated list of `key=value` pairs. Log export uses `OTEL_EXPORTER_OTLP_LOGS_ENDPOINT`, `OTEL_EXPORTER_OTLP_LOGS_PROTOCOL`, and `OTEL_EXPORTER_OTLP_LOGS_HEADERS` when those are set.
            - `--telemetry` records traces and metrics for one connector command. The default is off. A command can turn the same pipeline on for every invocation with `EnableTelemetry`. `run` always records telemetry and ignores this flag. `check-config` and `health` accept the flag and ignore it. `help` and `version` accept the flag, ignore it, and still do not build a host. A short command flushes traces, metrics, and logs before it returns.
            - `--json` writes one JSON document to standard output for `check-config`, `health`, `version`, `help`, and connector commands. Success is `{success}`. Failure is `{failure}`. `run` accepts the flag and ignores it, and its logs stay on standard output. A command that owns standard output, such as `mcp serve`, accepts the flag and ignores it. Every other command sends console logs to standard error so standard output stays the command result.
            - `Logging:LogLevel` sets Microsoft.Extensions.Logging levels. The built-in rolling file is `LogFile`. `LogFile:Path` defaults to `logs/worker-.json` under the instance directory. `check-config` prints the active log writer.
            - `health` reads `health.json` from the instance directory. The host rewrites that file on each health publish (`Health:PublisherPeriodSeconds`, default 60). Exit 0 is Healthy or Degraded, 1 is Unhealthy, 2 means the file is missing, 3 means it is stale, and 4 means it cannot be read. A file is stale when its age is greater than the publisher period multiplied by `Health:FileStaleMultiplier` (default 3). The period stored in the file is used when it is positive.

            Instance options, `--telemetry`, and `--json` are recursive on the root command, so every command accepts them. Built-in help (`<command> --help`) shows `--instance-dir`, `--instance`, `--telemetry`, and `--json`. A subcommand's `Options` collection does not include those recursive ancestors, so the tree above lists them on the root only.

            - `--instance-dir <path>`, or `{identity.InstanceDirectoryVariable}`.
            - `--instance <name>`, or `{identity.InstanceVariable}`. With no directory, the directory is `{identity.InstancesRootVariable}/<name>`.
            - `{identity.InstancesRootVariable}` defaults to `%ProgramData%\{identity.Name}\instances` on Windows and `{identity.LinuxInstancesRoot}` on Linux.
            - With nothing set, the instance is `default` and its directory is the install directory.
            """;
    }
}
