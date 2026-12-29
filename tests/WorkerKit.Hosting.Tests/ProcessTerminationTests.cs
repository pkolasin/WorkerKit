using System.Diagnostics;
using WorkerKit.Abstractions.Commands;
using WorkerKit.Hosting;

namespace WorkerKit.Hosting.Tests;

public sealed class ProcessTerminationTests
{
    [Fact]
    public void InvocationConfiguration_disables_termination_timeout_for_run_and_default_command()
    {
        var commands = WorkerCommands.Create([]);

        var defaultParse = commands.Parse([]);
        Assert.True(commands.IsRunCommand(defaultParse));
        Assert.Null(commands.CreateInvocationConfiguration(defaultParse).ProcessTerminationTimeout);

        var runParse = commands.Parse(["run"]);
        Assert.True(commands.IsRunCommand(runParse));
        Assert.Null(commands.CreateInvocationConfiguration(runParse).ProcessTerminationTimeout);
    }

    [Fact]
    public void InvocationConfiguration_uses_30s_termination_timeout_for_cli_commands_including_nested_run()
    {
        var commands = WorkerCommands.Create([]);
        commands.AddGroup("jobs", "Job commands", group => group.Add<NestedRunCommand>());

        foreach (string[] args in (string[][])[["version"], ["check-config"], ["jobs", "run"]])
        {
            var parse = commands.Parse(args);
            Assert.False(commands.IsRunCommand(parse));
            Assert.Equal(
                WorkerCommands.CliCommandTerminationTimeout,
                commands.CreateInvocationConfiguration(parse).ProcessTerminationTimeout);
        }
    }

    [Theory]
    [InlineData("sigterm-run", "DRAINED")]
    [InlineData("sigterm-prebuilt", "DRAINED")]
    [InlineData("sigterm-cmd", "CLEANED_UP")]
    public async Task Sigterm_allows_shutdown_or_cleanup_longer_than_two_seconds_and_exits_zero(
        string mode,
        string expectedMarker)
    {
        if (OperatingSystem.IsWindows())
        {
            // POSIX SIGTERM is Unix-specific; Windows Ctrl+C/Service paths are covered by the unit tests above.
            return;
        }

        var probe = Path.Combine(AppContext.BaseDirectory, "WorkerKit.FileLogProbe.dll");
        Assert.True(File.Exists(probe), $"Probe binary not found at {probe}");

        var instanceDir = Path.Combine(Path.GetTempPath(), $"wk-sig-{Guid.NewGuid().ToString("N")[..12]}");
        Directory.CreateDirectory(instanceDir);
        Process? process = null;
        try
        {
            process = new Process
            {
                StartInfo = new ProcessStartInfo("dotnet")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                },
            };
            process.StartInfo.ArgumentList.Add("exec");
            process.StartInfo.ArgumentList.Add(probe);
            process.StartInfo.ArgumentList.Add(mode);
            process.StartInfo.ArgumentList.Add(instanceDir);
            process.StartInfo.ArgumentList.Add("3200");

            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var stdoutLines = new List<string>();
            var stderrLines = new List<string>();
            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data is null)
                {
                    return;
                }

                lock (stdoutLines)
                {
                    stdoutLines.Add(e.Data);
                }

                if (string.Equals(e.Data.Trim(), "READY", StringComparison.Ordinal))
                {
                    ready.TrySetResult();
                }
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is not null)
                {
                    lock (stderrLines)
                    {
                        stderrLines.Add(e.Data);
                    }
                }
            };

            Assert.True(process.Start());
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            var exited = process.WaitForExitAsync();
            var first = await Task.WhenAny(ready.Task, exited, Task.Delay(TimeSpan.FromSeconds(15)));
            if (first != ready.Task)
            {
                string outText;
                string errText;
                lock (stdoutLines)
                {
                    outText = string.Join(Environment.NewLine, stdoutLines);
                }

                lock (stderrLines)
                {
                    errText = string.Join(Environment.NewLine, stderrLines);
                }

                Assert.Fail($"Probe did not report READY for {mode} (exited={process.HasExited}). Stdout:\n{outText}\nStderr:\n{errText}");
            }

            var stopwatch = Stopwatch.StartNew();
            SendSigterm(process.Id);

            using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await process.WaitForExitAsync(waitCts.Token);
            stopwatch.Stop();

            string stdout;
            string stderr;
            lock (stdoutLines)
            {
                stdout = string.Join(Environment.NewLine, stdoutLines);
            }

            lock (stderrLines)
            {
                stderr = string.Join(Environment.NewLine, stderrLines);
            }

            Assert.True(
                process.ExitCode == 0,
                $"Expected exit code 0 after SIGTERM for {mode}, got {process.ExitCode} after {stopwatch.Elapsed}. Stdout:\n{stdout}\nStderr:\n{stderr}");
            Assert.Contains(expectedMarker, stdout, StringComparison.Ordinal);
            Assert.True(
                stopwatch.Elapsed >= TimeSpan.FromSeconds(2.5),
                $"Expected shutdown to run past the old 2s System.CommandLine cutoff, elapsed {stopwatch.Elapsed}.");
        }
        finally
        {
            if (process is not null)
            {
                if (!process.HasExited)
                {
                    try { process.Kill(entireProcessTree: true); } catch { }
                }

                process.Dispose();
            }

            try
            {
                Directory.Delete(instanceDir, recursive: true);
            }
            catch
            {
            }
        }
    }

    private static void SendSigterm(int pid)
    {
        using var kill = Process.Start(new ProcessStartInfo("kill", $"-TERM {pid}")
        {
            RedirectStandardError = true,
            UseShellExecute = false,
        })!;
        kill.WaitForExit(5000);
        Assert.Equal(0, kill.ExitCode);
    }

    private sealed class NestedRunCommand : IWorkerCommand
    {
        public static CommandSpec Spec { get; } = new("run", "Nested run command.");

        public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken) =>
            Task.FromResult(0);
    }
}
