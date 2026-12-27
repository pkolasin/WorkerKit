using WorkerKit.Abstractions.Pipeline;

namespace WorkerKit.Hosting.Workers;

internal static class ConfiguredWorkersOptionsBinding
{
    public static void Bind(ConfiguredWorkersOptions options, IConfiguration configuration, string sectionPath)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(configuration);

        options.BoundSectionPath = sectionPath;
        options.Instances.Clear();
        options.DuplicateNames.Clear();

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var child in configuration.GetChildren())
        {
            var instanceName = child.Key;
            if (string.IsNullOrWhiteSpace(instanceName))
            {
                continue;
            }

            if (!seen.Add(instanceName))
            {
                options.DuplicateNames.Add(instanceName);
                continue;
            }

            var instance = new ConfiguredWorkerInstanceOptions
            {
                Name = instanceName,
                Type = child["Type"]?.Trim() ?? "",
                SectionPath = child.Path,
            };

            if (ContinuousWorkerOptionsBinding.TryGetBool(child, "Enabled", out var enabled))
            {
                instance.Enabled = enabled;
            }

            var rawShutdownPhase = child["ShutdownPhase"]?.Trim();
            if (!string.IsNullOrWhiteSpace(rawShutdownPhase)
                && !int.TryParse(rawShutdownPhase, out _)
                && Enum.TryParse<WorkerPipelinePhase>(rawShutdownPhase, ignoreCase: true, out var phase)
                && Enum.IsDefined(phase))
            {
                instance.ShutdownPhase = phase;
            }

            var restartSection = child.GetSection("Restart");
            if (restartSection.Exists())
            {
                instance.HasRestart = true;
                ContinuousWorkerOptionsBinding.BindRestartPolicy(restartSection, instance.Restart);
            }

            var watchdogSection = child.GetSection("Watchdog");
            if (watchdogSection.Exists())
            {
                instance.HasWatchdog = true;
                ContinuousWorkerOptionsBinding.BindWatchdogOptions(watchdogSection, instance.Watchdog);
            }

            options.Instances[instanceName] = instance;
        }
    }
}
