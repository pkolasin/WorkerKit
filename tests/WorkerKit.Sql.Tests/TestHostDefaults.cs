using System.Runtime.CompilerServices;

namespace WorkerKit.Sql.Tests;

internal static class TestHostDefaults
{
    [ModuleInitializer]
    internal static void DisableConfigurationReloadWatchers()
    {
        Environment.SetEnvironmentVariable("DOTNET_hostBuilder__reloadConfigOnChange", "false");
    }
}
