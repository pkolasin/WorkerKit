using System.Globalization;

namespace WorkerKit.Hosting.Configuration;

/// <summary>Reads primitive configuration values without the reflection binder.</summary>
internal static class ConfigurationValues
{
    public static string GetString(IConfiguration configuration, string key, string defaultValue)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return configuration[key] ?? defaultValue;
    }

    public static bool GetBoolean(IConfiguration configuration, string key, bool defaultValue)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var text = configuration[key];
        if (string.IsNullOrWhiteSpace(text))
        {
            return defaultValue;
        }

        if (bool.TryParse(text, out var value))
        {
            return value;
        }

        throw new InvalidOperationException(
            string.Create(CultureInfo.InvariantCulture, $"Configuration value '{key}' is not a boolean."));
    }
}
