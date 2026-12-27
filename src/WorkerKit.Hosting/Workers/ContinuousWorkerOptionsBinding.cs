using System.Globalization;

namespace WorkerKit.Hosting.Workers;

internal static class ContinuousWorkerOptionsBinding
{
    public static void Bind(ContinuousWorkerOptions options, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(configuration);

        var hasAny = configuration is IConfigurationSection section
            ? section.Exists()
            : configuration.GetChildren().Any();
        if (!hasAny)
        {
            return;
        }

        options.HasSection = true;
        if (TryGetBool(configuration, "Enabled", out var enabled))
        {
            options.Enabled = enabled;
        }

        BindRestartPolicy(configuration.GetSection("Restart"), options.Restart);
        BindWatchdogOptions(configuration.GetSection("Watchdog"), options.Watchdog);
    }

    public static void BindRestartPolicy(IConfigurationSection section, WorkerRestartPolicy policy)
    {
        if (!section.Exists())
        {
            return;
        }

        if (TryGetTimeSpan(section, "InitialDelay", out var initialDelay))
        {
            policy.InitialDelay = initialDelay;
        }

        if (TryGetTimeSpan(section, "MaxDelay", out var maxDelay))
        {
            policy.MaxDelay = maxDelay;
        }

        if (TryGetDouble(section, "BackoffMultiplier", out var multiplier))
        {
            policy.BackoffMultiplier = multiplier;
        }

        if (TryGetDouble(section, "JitterRatio", out var jitter))
        {
            policy.JitterRatio = jitter;
        }

        if (TryGetTimeSpan(section, "ResetAfter", out var resetAfter))
        {
            policy.ResetAfter = resetAfter;
        }

        if (TryGetNullableInt(section, "MaxRestarts", out var maxRestarts))
        {
            policy.MaxRestarts = maxRestarts;
        }

        if (TryGetEnum<WorkerRestartExhaustedBehavior>(section, "OnExhausted", out var onExhausted))
        {
            policy.OnExhausted = onExhausted;
        }
    }

    public static void BindWatchdogOptions(IConfigurationSection section, ActivityWatchdogOptions watchdog)
    {
        if (!section.Exists())
        {
            return;
        }

        if (TryGetNullableTimeSpan(section, "InactivityTimeout", out var timeout))
        {
            watchdog.InactivityTimeout = timeout;
        }

        if (TryGetEnum<InactivityAction>(section, "Action", out var action))
        {
            watchdog.Action = action;
        }

        if (TryGetTimeSpan(section, "CheckInterval", out var interval))
        {
            watchdog.CheckInterval = interval;
        }
    }

    public static void ValidateRestartAndWatchdog(
        string prefix,
        WorkerRestartPolicy? restart,
        ActivityWatchdogOptions? watchdog,
        IConfigurationSection? rawSection,
        List<string> failures)
    {
        if (rawSection is not null && rawSection.Exists())
        {
            ValidateRawRestartKeys(prefix, rawSection.GetSection("Restart"), failures);
            ValidateRawWatchdogKeys(prefix, rawSection.GetSection("Watchdog"), failures);
        }

        if (restart is not null)
        {
            if (restart.InitialDelay < TimeSpan.Zero)
            {
                failures.Add($"{prefix}:Restart:InitialDelay must be zero or positive.");
            }

            if (restart.MaxDelay < TimeSpan.Zero)
            {
                failures.Add($"{prefix}:Restart:MaxDelay must be zero or positive.");
            }

            if (restart.MaxDelay < restart.InitialDelay)
            {
                failures.Add($"{prefix}:Restart:MaxDelay must be greater than or equal to InitialDelay.");
            }

            if (double.IsNaN(restart.BackoffMultiplier) || double.IsInfinity(restart.BackoffMultiplier) || restart.BackoffMultiplier < 1.0)
            {
                failures.Add($"{prefix}:Restart:BackoffMultiplier must be a finite number >= 1.0.");
            }

            if (double.IsNaN(restart.JitterRatio) || double.IsInfinity(restart.JitterRatio) || restart.JitterRatio < 0.0 || restart.JitterRatio > 1.0)
            {
                failures.Add($"{prefix}:Restart:JitterRatio must be between 0.0 and 1.0.");
            }

            if (restart.ResetAfter < TimeSpan.Zero)
            {
                failures.Add($"{prefix}:Restart:ResetAfter must be zero or positive.");
            }

            if (restart.MaxRestarts is < 0)
            {
                failures.Add($"{prefix}:Restart:MaxRestarts must be zero or positive when specified.");
            }

            if (!Enum.IsDefined(restart.OnExhausted))
            {
                failures.Add($"{prefix}:Restart:OnExhausted must be a valid WorkerRestartExhaustedBehavior value.");
            }
        }

        if (watchdog is not null)
        {
            if (watchdog.InactivityTimeout is { } timeout && timeout <= TimeSpan.Zero)
            {
                failures.Add($"{prefix}:Watchdog:InactivityTimeout must be positive when specified.");
            }

            if (watchdog.CheckInterval <= TimeSpan.Zero)
            {
                failures.Add($"{prefix}:Watchdog:CheckInterval must be positive.");
            }

            if (!Enum.IsDefined(watchdog.Action))
            {
                failures.Add($"{prefix}:Watchdog:Action must be a valid InactivityAction value.");
            }
        }
    }

    private static void ValidateRawRestartKeys(string prefix, IConfigurationSection section, List<string> failures)
    {
        if (!section.Exists())
        {
            return;
        }

        foreach (var child in section.GetChildren())
        {
            switch (child.Key.ToUpperInvariant())
            {
                case "INITIALDELAY":
                case "MAXDELAY":
                case "RESETAFTER":
                    if (!string.IsNullOrWhiteSpace(child.Value)
                        && !TimeSpan.TryParse(child.Value, CultureInfo.InvariantCulture, out _))
                    {
                        failures.Add($"{prefix}:Restart:{child.Key} is not a valid TimeSpan ('{child.Value}').");
                    }
                    break;
                case "BACKOFFMULTIPLIER":
                case "JITTERRATIO":
                    if (!string.IsNullOrWhiteSpace(child.Value)
                        && !double.TryParse(child.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                    {
                        failures.Add($"{prefix}:Restart:{child.Key} is not a valid number ('{child.Value}').");
                    }
                    break;
                case "MAXRESTARTS":
                    if (!string.IsNullOrWhiteSpace(child.Value)
                        && !int.TryParse(child.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                    {
                        failures.Add($"{prefix}:Restart:MaxRestarts is not a valid integer ('{child.Value}').");
                    }
                    break;
                case "ONEXHAUSTED":
                    if (!string.IsNullOrWhiteSpace(child.Value)
                        && !Enum.TryParse<WorkerRestartExhaustedBehavior>(child.Value, ignoreCase: true, out _))
                    {
                        failures.Add($"{prefix}:Restart:OnExhausted is not a valid value ('{child.Value}').");
                    }
                    break;
                default:
                    failures.Add($"{prefix}:Restart:{child.Key} is not a recognized Restart option.");
                    break;
            }
        }
    }

    private static void ValidateRawWatchdogKeys(string prefix, IConfigurationSection section, List<string> failures)
    {
        if (!section.Exists())
        {
            return;
        }

        foreach (var child in section.GetChildren())
        {
            switch (child.Key.ToUpperInvariant())
            {
                case "INACTIVITYTIMEOUT":
                case "CHECKINTERVAL":
                    if (!string.IsNullOrWhiteSpace(child.Value)
                        && !TimeSpan.TryParse(child.Value, CultureInfo.InvariantCulture, out _))
                    {
                        failures.Add($"{prefix}:Watchdog:{child.Key} is not a valid TimeSpan ('{child.Value}').");
                    }
                    break;
                case "ACTION":
                    if (!string.IsNullOrWhiteSpace(child.Value)
                        && !Enum.TryParse<InactivityAction>(child.Value, ignoreCase: true, out _))
                    {
                        failures.Add($"{prefix}:Watchdog:Action is not a valid InactivityAction ('{child.Value}').");
                    }
                    break;
                default:
                    failures.Add($"{prefix}:Watchdog:{child.Key} is not a recognized Watchdog option.");
                    break;
            }
        }
    }

    internal static bool TryGetBool(IConfiguration section, string key, out bool value)
    {
        var raw = section[key];
        if (!string.IsNullOrWhiteSpace(raw) && bool.TryParse(raw, out value))
        {
            return true;
        }

        value = false;
        return false;
    }

    private static bool TryGetTimeSpan(IConfigurationSection section, string key, out TimeSpan value)
    {
        var raw = section[key];
        if (!string.IsNullOrWhiteSpace(raw) && TimeSpan.TryParse(raw, CultureInfo.InvariantCulture, out value))
        {
            return true;
        }

        value = default;
        return false;
    }

    private static bool TryGetNullableTimeSpan(IConfigurationSection section, string key, out TimeSpan? value)
    {
        var child = section.GetSection(key);
        if (!child.Exists())
        {
            value = null;
            return false;
        }

        if (string.IsNullOrWhiteSpace(child.Value))
        {
            value = null;
            return true;
        }

        if (TimeSpan.TryParse(child.Value, CultureInfo.InvariantCulture, out var parsed))
        {
            value = parsed;
            return true;
        }

        value = null;
        return false;
    }

    private static bool TryGetDouble(IConfigurationSection section, string key, out double value)
    {
        var raw = section[key];
        if (!string.IsNullOrWhiteSpace(raw)
            && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
        {
            return true;
        }

        value = 0;
        return false;
    }

    private static bool TryGetNullableInt(IConfigurationSection section, string key, out int? value)
    {
        var child = section.GetSection(key);
        if (!child.Exists())
        {
            value = null;
            return false;
        }

        if (string.IsNullOrWhiteSpace(child.Value))
        {
            value = null;
            return true;
        }

        if (int.TryParse(child.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            value = parsed;
            return true;
        }

        value = null;
        return false;
    }

    private static bool TryGetEnum<TEnum>(IConfigurationSection section, string key, out TEnum value)
        where TEnum : struct, Enum
    {
        var raw = section[key];
        if (!string.IsNullOrWhiteSpace(raw) && Enum.TryParse(raw, ignoreCase: true, out value))
        {
            return true;
        }

        value = default;
        return false;
    }
}
