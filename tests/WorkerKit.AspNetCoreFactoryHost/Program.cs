using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using WorkerKit.Hosting.AspNetCore;

namespace WorkerKit.AspNetCoreFactoryHost;

/// <summary>Marker service resolved by tests to prove the captured service provider is still alive.</summary>
public sealed class FactoryMarker;

/// <summary>Entry point used by <c>WebApplicationFactory&lt;Program&gt;</c>. It ends with <c>RunWorkerKitAsync()</c>.</summary>
public sealed class Program
{
    public static async Task<int> Main(string[] args)
    {
        args = UseTemporaryInstanceDirectory(args);
        var builder = WorkerWebHost.CreateBuilder(args);
        builder.AddWorkerKitWebHost(args, static options => options.OperatingSystemIntegration = false);
        builder.Services.AddSingleton<FactoryMarker>();

        var app = builder.Build();
        app.MapGet("/ping", () => "pong");
        app.MapWorkerKitHealth();

        return await app.RunWorkerKitAsync();
    }

    /// <summary>
    /// WebApplicationFactory uses the project directory as the content root, and the default instance
    /// directory is that content root. Keep health.json, workers.json, logs, and the IPC socket out of
    /// the source tree unless the caller already selected an instance directory.
    /// </summary>
    private static string[] UseTemporaryInstanceDirectory(string[] args)
    {
        if (HasInstanceSelection(args))
        {
            return args;
        }

        var directory = Path.Combine(
            Path.GetTempPath(),
            "wk-factory-host",
            Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Directory.CreateDirectory(directory);
        return [.. args, "--instance-dir", directory];
    }

    private static bool HasInstanceSelection(string[] args)
    {
        foreach (var arg in args)
        {
            if (arg.Equals("--instance-dir", StringComparison.OrdinalIgnoreCase)
                || arg.StartsWith("--instance-dir=", StringComparison.OrdinalIgnoreCase)
                || arg.Equals("--instance", StringComparison.OrdinalIgnoreCase)
                || arg.StartsWith("--instance=", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            var key = entry.Key as string;
            if (key is null || entry.Value is not string value || string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            if (key.EndsWith("_INSTANCE_DIR", StringComparison.OrdinalIgnoreCase)
                || key.EndsWith("_INSTANCE", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
