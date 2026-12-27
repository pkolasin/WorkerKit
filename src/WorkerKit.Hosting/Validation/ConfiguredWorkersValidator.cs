using WorkerKit.Abstractions.Pipeline;
using WorkerKit.Hosting.Workers;

namespace WorkerKit.Hosting.Validation;

/// <summary>
/// Validates <see cref="ConfiguredWorkersOptions"/> during startup and <c>check-config</c>.
/// Checks missing/unknown types, duplicate names, collisions with statically registered workers,
/// invalid Restart/Watchdog values, unknown keys, and type-specific validator errors.
/// </summary>
public sealed class ConfiguredWorkersValidator : IValidateOptions<ConfiguredWorkersOptions>
{
    private static readonly HashSet<string> CommonInstanceKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "Type",
        "Enabled",
        "ShutdownPhase",
        "Restart",
        "Watchdog",
    };

    private readonly IConfiguration _configuration;
    private readonly WorkerTypeRegistry _registry;
    private readonly RegisteredContinuousWorkerNames? _staticWorkers;

    /// <summary>Creates a validator for configured worker instances.</summary>
    /// <param name="configuration">Application configuration.</param>
    /// <param name="registry">Registered worker type factories.</param>
    public ConfiguredWorkersValidator(IConfiguration configuration, WorkerTypeRegistry registry)
        : this(configuration, registry, staticWorkers: null)
    {
    }

    internal ConfiguredWorkersValidator(
        IConfiguration configuration,
        WorkerTypeRegistry registry,
        RegisteredContinuousWorkerNames? staticWorkers)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(registry);
        _configuration = configuration;
        _registry = registry;
        _staticWorkers = staticWorkers;
    }

    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, ConfiguredWorkersOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();
        var sectionPath = string.IsNullOrWhiteSpace(options.BoundSectionPath)
            ? ConfiguredWorkersOptions.SectionName
            : options.BoundSectionPath;

        foreach (var duplicate in options.DuplicateNames)
        {
            failures.Add($"{sectionPath}:{duplicate} is defined more than once (names are compared case-insensitively).");
        }

        // Also detect case-insensitive duplicate keys directly from raw configuration providers when possible.
        var rootSection = _configuration.GetSection(sectionPath);
        if (rootSection.Exists())
        {
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var child in rootSection.GetChildren())
            {
                if (!seenNames.Add(child.Key))
                {
                    failures.Add($"{sectionPath}:{child.Key} is defined more than once (names are compared case-insensitively).");
                }
            }
        }

        foreach (var (instanceName, instance) in options.Instances)
        {
            var prefix = $"{sectionPath}:{instanceName}";
            var instanceSection = _configuration.GetSection(prefix);

            if (_staticWorkers is not null && _staticWorkers.Contains(instanceName))
            {
                failures.Add($"{prefix} collides with a statically registered continuous worker named '{instanceName}'.");
            }

            var rawEnabled = instanceSection["Enabled"];
            if (!string.IsNullOrWhiteSpace(rawEnabled) && !bool.TryParse(rawEnabled, out _))
            {
                failures.Add($"{prefix}:Enabled is not a valid boolean ('{rawEnabled}').");
            }

            var rawShutdownPhase = instanceSection["ShutdownPhase"]?.Trim();
            if (!string.IsNullOrWhiteSpace(rawShutdownPhase)
                && (int.TryParse(rawShutdownPhase, out _)
                    || !Enum.TryParse<WorkerPipelinePhase>(rawShutdownPhase, ignoreCase: true, out var parsedPhase)
                    || !Enum.IsDefined(parsedPhase)))
            {
                failures.Add($"{prefix}:ShutdownPhase is not a valid WorkerPipelinePhase ('{rawShutdownPhase}'). Allowed values: None, Input, Output.");
            }

            ContinuousWorkerOptionsBinding.ValidateRestartAndWatchdog(
                prefix,
                instance.Restart,
                instance.Watchdog,
                instanceSection,
                failures);

            if (string.IsNullOrWhiteSpace(instance.Type))
            {
                failures.Add($"{prefix}:Type is required.");
                continue;
            }

            if (!_registry.TryGet(instance.Type, out var factory))
            {
                var known = _registry.TypeNames.Count == 0
                    ? "(none registered)"
                    : string.Join(", ", _registry.TypeNames.OrderBy(static n => n, StringComparer.OrdinalIgnoreCase));
                failures.Add($"{prefix}:Type '{instance.Type}' is not registered. Known types: {known}.");
                continue;
            }

            if (options.RejectUnknownKeys && !_registry.HasCustomValidator(instance.Type) && instanceSection.Exists())
            {
                foreach (var child in instanceSection.GetChildren())
                {
                    if (!CommonInstanceKeys.Contains(child.Key))
                    {
                        failures.Add($"{prefix}:{child.Key} is not a recognized key for worker type '{instance.Type}'.");
                    }
                }
            }

            var customErrors = factory.Validate(instanceSection);
            if (customErrors is not null)
            {
                foreach (var error in customErrors)
                {
                    if (!string.IsNullOrWhiteSpace(error))
                    {
                        failures.Add($"{prefix}: {error}");
                    }
                }
            }
        }

        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }
}
