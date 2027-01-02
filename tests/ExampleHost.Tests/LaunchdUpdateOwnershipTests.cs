using System.Diagnostics;

namespace ExampleHost.Tests;

public sealed class LaunchdUpdateOwnershipTests
{
    [Fact]
    public async Task Update_restores_ownership_of_configuration_and_instance_data()
    {
        if (OperatingSystem.IsWindows() || !File.Exists("/bin/bash"))
        {
            return;
        }

        var root = Path.Combine(Path.GetTempPath(), "wk-launchd-owner-" + Guid.NewGuid().ToString("N"));
        try
        {
            var install = Path.Combine(root, "installed app");
            var publish = Path.Combine(root, "publish");
            var bin = Path.Combine(root, "bin");
            var launchd = Path.Combine(publish, "deploy", "launchd");
            Directory.CreateDirectory(install);
            Directory.CreateDirectory(launchd);
            Directory.CreateDirectory(bin);

            var source = RepoPaths.RepoFile("src/WorkerKit.Hosting/build/deploy/launchd");
            foreach (var script in Directory.GetFiles(source, "*.sh"))
            {
                File.Copy(script, Path.Combine(launchd, Path.GetFileName(script)));
            }

            File.WriteAllText(Path.Combine(publish, "workerkit.app.json"),
                "{\n  \"kebabName\": \"wk-owner-test\",\n  \"linuxExecutable\": \"App\",\n  \"assemblyFile\": \"App.dll\",\n  \"linuxInstallPath\": \"/opt/wk-owner-test\",\n  \"linuxInstancesRoot\": \"/var/lib/wk-owner-test\"\n}\n");
            WriteExecutable(Path.Combine(publish, "App"), "#!/bin/sh\necho version-new\n");
            File.WriteAllText(Path.Combine(publish, "appsettings.json"), "new");
            File.WriteAllText(Path.Combine(install, "appsettings.json"), "old");
            File.WriteAllText(Path.Combine(install, "appsettings.Production.json"), "production");
            File.WriteAllText(Path.Combine(install, "appsettings.instance.template.json"), "{}");
            Directory.CreateDirectory(Path.Combine(install, "data"));
            File.WriteAllText(Path.Combine(install, "data", "state"), "state");

            var log = Path.Combine(root, "chown.log");
            WriteExecutable(Path.Combine(bin, "id"), "#!/bin/sh\nif [ \"$1\" = \"-u\" ]; then echo 0; else /usr/bin/id \"$@\"; fi\n");
            WriteExecutable(Path.Combine(bin, "chown"), "#!/bin/sh\nprintf '%s\\n' \"$*\" >> \"$WK_CHOWN_LOG\"\n");
            WriteExecutable(Path.Combine(bin, "stat"),
                "#!/bin/sh\ncase \"$3\" in\n  */appsettings.json|*/appsettings.Production.json|*/data) echo 501:20 ;;\n  *) echo 0:0 ;;\nesac\n");
            WriteExecutable(Path.Combine(bin, "launchctl"), "#!/bin/sh\nexit 1\n");
            WriteExecutable(Path.Combine(bin, "codesign"), "#!/bin/sh\nexit 0\n");

            var start = new ProcessStartInfo("/bin/bash")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            foreach (var arg in new[] { Path.Combine(launchd, "update.sh"), publish, "--install-dir", install, "--instances-root", Path.Combine(root, "instances"), "--default-instance" })
            {
                start.ArgumentList.Add(arg);
            }

            start.Environment["PATH"] = bin + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
            start.Environment["WK_CHOWN_LOG"] = log;
            using var process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            var output = await stdout + await stderr;
            Assert.True(process.ExitCode == 0, output);

            Assert.Equal("old", File.ReadAllText(Path.Combine(install, "appsettings.json")));
            Assert.Equal("production", File.ReadAllText(Path.Combine(install, "appsettings.Production.json")));
            Assert.Equal("state", File.ReadAllText(Path.Combine(install, "data", "state")));

            var calls = File.ReadAllLines(log).ToList();
            var reset = calls.IndexOf("-R root:wheel " + install);
            Assert.True(reset >= 0, string.Join("\n", calls));
            var restored = calls.Skip(reset + 1).ToList();
            Assert.Contains("501:20 " + Path.Combine(install, "appsettings.json"), restored);
            Assert.Contains("501:20 " + Path.Combine(install, "appsettings.Production.json"), restored);
            Assert.Contains("0:0 " + Path.Combine(install, "appsettings.instance.template.json"), restored);
            Assert.Contains("-R 501:20 " + Path.Combine(install, "data"), restored);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static void WriteExecutable(string path, string content)
    {
        File.WriteAllText(path, content);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}
