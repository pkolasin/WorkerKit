using System.Runtime.CompilerServices;

namespace WorkerKit.Samples.Tests;

internal static class TestHostDefaults
{
    [ModuleInitializer]
    internal static void DisableConfigurationReloadWatchers()
    {
        Environment.SetEnvironmentVariable("DOTNET_hostBuilder__reloadConfigOnChange", "false");
    }
}
