using WorkerKit.Hosting;

namespace WorkerKit.Hosting.Tests;

public sealed class ConfigurationWatcherTests
{
    [Fact]
    public void Disposing_an_instance_host_releases_its_configuration_watcher()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var before = CountInotifyInstances();
        for (var index = 0; index < 40; index++)
        {
            var root = Directory.CreateTempSubdirectory("wk-watch").FullName;
            var instance = Path.Combine(root, "inst");
            Directory.CreateDirectory(instance);
            using var host = WorkerHostBuilder.Create(
                ["--instance-dir", instance, "--hostBuilder:reloadConfigOnChange", "true"],
                contentRoot: root,
                environmentName: "Production",
                operatingSystemIntegration: false).Build();
        }

        var after = CountInotifyInstances();
        Assert.True(after - before < 10, $"inotify instances before {before}, after {after}");
    }

    private static int CountInotifyInstances()
    {
        var count = 0;
        foreach (var entry in Directory.EnumerateFileSystemEntries("/proc/self/fd"))
        {
            try
            {
                var link = new FileInfo(entry).LinkTarget;
                if (link != null && link.Contains("anon_inode:inotify", StringComparison.Ordinal))
                {
                    count++;
                }
            }
            catch (IOException)
            {
            }
        }

        return count;
    }
}
