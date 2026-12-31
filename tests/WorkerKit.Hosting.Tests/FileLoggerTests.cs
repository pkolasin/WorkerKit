using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using WorkerKit.Hosting;
using WorkerKit.Hosting.Cli;
using WorkerKit.Hosting.Cli.Handlers;
using WorkerKit.Hosting.Logging;
using WorkerKit.Testing;

namespace WorkerKit.Hosting.Tests;

public sealed class FileLoggerTests
{
    [Fact]
    public void Compact_lines_match_the_rendered_sample_shape()
    {
        var root = NewRoot();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 17, 17, 28, 0, 500, TimeSpan.Zero));
        clock.SetLocalTimeZone(TimeZoneInfo.Utc);
        using var host = CreateHost(root, clock);
        var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Probe.Category");
        logger.LogInformation("Hello {Name}", "World");
        logger.LogWarning("Disk {Percent} full", 90);
        using (logger.BeginScope(new Dictionary<string, object> { ["RequestId"] = "abc" }))
        {
            logger.LogInformation("Scoped {Item}", 7);
        }

        try
        {
            throw new InvalidOperationException("boom");
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed {Code}", 12);
        }

        using var activity = new Activity("work");
        activity.SetIdFormat(ActivityIdFormat.W3C);
        activity.Start();
        logger.LogInformation("Traced");
        var trace = activity.TraceId.ToHexString();
        var span = activity.SpanId.ToHexString();
        activity.Stop();
        host.Dispose();

        var lines = ReadOwnLines(root).Select(line => JsonDocument.Parse(line).RootElement).ToArray();
        var hello = Find(lines, "Hello World");
        Assert.Equal("2026-12-17T17:28:00.5000000Z", hello.GetProperty("@t").GetString());
        Assert.Equal("Hello {Name}", hello.GetProperty("@mt").GetString());
        Assert.Equal("7eb6ecf0", hello.GetProperty("@i").GetString());
        Assert.False(hello.TryGetProperty("@l", out _));
        Assert.Equal("World", hello.GetProperty("Name").GetString());
        Assert.Equal("Probe.Category", hello.GetProperty("SourceContext").GetString());
        Assert.False(string.IsNullOrEmpty(hello.GetProperty("Application").GetString()));
        Assert.Equal("default", hello.GetProperty("Instance").GetString());

        var warning = Find(lines, "Disk 90 full");
        Assert.Equal("Warning", warning.GetProperty("@l").GetString());
        Assert.Equal(90, warning.GetProperty("Percent").GetInt32());
        Assert.Equal("93b572dc", warning.GetProperty("@i").GetString());

        var scoped = Find(lines, "Scoped 7");
        Assert.Equal(7, scoped.GetProperty("Item").GetInt32());
        Assert.Equal("abc", scoped.GetProperty("RequestId").GetString());
        Assert.Equal("eee8f715", scoped.GetProperty("@i").GetString());

        var failed = Find(lines, "Failed 12");
        Assert.Equal("Error", failed.GetProperty("@l").GetString());
        Assert.Contains("boom", failed.GetProperty("@x").GetString(), StringComparison.Ordinal);
        Assert.Equal(12, failed.GetProperty("Code").GetInt32());
        Assert.Equal("8196636a", failed.GetProperty("@i").GetString());

        var traced = Find(lines, "Traced");
        Assert.Equal(trace, traced.GetProperty("@tr").GetString());
        Assert.Equal(span, traced.GetProperty("@sp").GetString());
        Assert.Equal("4f51f2fa", traced.GetProperty("@i").GetString());
    }

    [Fact]
    public void Daily_roll_follows_the_local_date_and_retention_keeps_the_newest_own_files()
    {
        var root = NewRoot();
        var logs = Path.Combine(root, "logs");
        Directory.CreateDirectory(logs);
        File.WriteAllText(Path.Combine(logs, "worker-20261201.json"), "old-1\n");
        File.WriteAllText(Path.Combine(logs, "worker-20261202.json"), "old-2\n");
        File.WriteAllText(Path.Combine(logs, "worker-20261203.json"), "old-3\n");
        File.WriteAllText(Path.Combine(logs, "notes.txt"), "keep\n");
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 17, 8, 0, 0, TimeSpan.Zero));
        clock.SetLocalTimeZone(TimeZoneInfo.Utc);
        using var host = CreateHost(root, clock, "LogFile:RetainedFileCount", "2");
        var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("probe");
        logger.LogInformation("day-one");
        host.Services.GetRequiredService<ILogFlusher>().Flush();
        Assert.True(File.Exists(Path.Combine(logs, "worker-20261217.json")));

        clock.SetUtcNow(new DateTimeOffset(2026, 12, 18, 8, 0, 0, TimeSpan.Zero));
        logger.LogInformation("day-two");
        host.Dispose();

        Assert.True(File.Exists(Path.Combine(logs, "worker-20261218.json")));
        Assert.False(File.Exists(Path.Combine(logs, "worker-20261201.json")));
        Assert.False(File.Exists(Path.Combine(logs, "worker-20261202.json")));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(logs, "notes.txt")).Trim());
        var kept = Directory.EnumerateFiles(logs, "worker-*.json")
            .Select(path => Path.GetFileName(path)!)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(new[] { "worker-20261217.json", "worker-20261218.json" }, kept);
    }

    [Fact]
    public void Size_limit_rolls_to_a_numbered_part()
    {
        var root = NewRoot();
        using var host = CreateHost(root, ("LogFile:FileSizeLimitMB", "1"));
        var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("probe");
        var payload = new string('x', 200_000);
        for (var index = 0; index < 8; index++)
        {
            logger.LogInformation("chunk {Index} {Payload}", index, payload);
        }

        host.Dispose();
        var names = Directory.EnumerateFiles(Path.Combine(root, "logs"))
            .Select(Path.GetFileName)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        Assert.Contains(names, name => name!.EndsWith("_001.json", StringComparison.Ordinal));
        foreach (var line in ReadOwnLines(root))
        {
            JsonDocument.Parse(line);
        }
    }

    [Fact]
    public void Directory_limit_deletes_the_oldest_own_file_and_keeps_the_current_one()
    {
        var root = NewRoot();
        var logs = Path.Combine(root, "logs");
        Directory.CreateDirectory(logs);
        var old = Path.Combine(logs, "worker-20200101.json");
        File.WriteAllBytes(old, new byte[2 * 1024 * 1024]);
        using var host = CreateHost(root, ("LogFile:DirectorySizeLimitMB", "1"));
        host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("probe").LogInformation("current");
        host.Dispose();

        Assert.False(File.Exists(old));
        Assert.Contains(ReadOwnLines(root), line => line.Contains("current", StringComparison.Ordinal));
    }

    [Fact]
    public void A_full_queue_drops_lines_and_writes_one_warning()
    {
        var root = NewRoot();
        var logs = Path.Combine(root, "logs");
        Directory.CreateDirectory(logs);
        using var host = CreateHost(root, ("LogFile:QueueCapacity", "8"));
        var probe = ProbePath();
        var lockPath = Path.Combine(logs, "worker-.lock");
        var holder = StartHold(probe, lockPath, 30_000);
        var ready = lockPath + ".ready";
        var waited = 0;
        while (!File.Exists(ready) && waited < 50)
        {
            Thread.Sleep(100);
            waited++;
        }

        Assert.True(File.Exists(ready), "The lock holder did not start.");
        var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("probe");
        for (var index = 0; index < 40; index++)
        {
            logger.LogInformation("flood {Index}", index);
        }

        Thread.Sleep(800);
        holder.Kill(entireProcessTree: true);
        Assert.True(holder.WaitForExit(10_000));
        host.Dispose();

        var documents = ReadOwnLines(root).Select(line => JsonDocument.Parse(line).RootElement).ToList();
        var warnings = documents.Where(document =>
            document.TryGetProperty("@mt", out var template)
            && template.GetString() == "File logger dropped {DroppedCount} log entries.").ToList();
        Assert.NotEmpty(warnings);
        var dropped = warnings.Sum(document => document.GetProperty("DroppedCount").GetInt32());
        var floods = documents.Count(document =>
            document.TryGetProperty("@m", out var message)
            && message.GetString()!.StartsWith("flood ", StringComparison.Ordinal));
        Assert.True(dropped > 0);
        Assert.Equal(40, floods + dropped);
        Assert.All(warnings, document => Assert.Equal("Warning", document.GetProperty("@l").GetString()));
    }

    [Fact]
    public void Dispose_flushes_buffered_lines()
    {
        var root = NewRoot();
        using var host = CreateHost(root);
        var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("probe");
        logger.LogInformation("flushed-on-flush");
        host.Services.GetRequiredService<ILogFlusher>().Flush();
        Assert.Contains(ReadOwnLines(root), line => line.Contains("flushed-on-flush", StringComparison.Ordinal));
        logger.LogInformation("flushed-on-dispose");
        host.Dispose();
        Assert.Contains(ReadOwnLines(root), line => line.Contains("flushed-on-dispose", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Scope_run_skips_commands_and_still_writes_from_a_run_host()
    {
        await using var tester = WorkerAppTester.Create<FileLoggerTests>()
            .UseSetting("LogFile:Scope", "Run")
            .ConfigureApp(app => app.Commands.Add<MarkerCommand>())
            .Build();
        var result = await tester.RunCommandAsync("marker");
        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.DoesNotContain("stderr-log-marker", string.Join('\n', ReadOwnLines(tester.InstanceDirectory)), StringComparison.Ordinal);

        var root = NewRoot();
        using var host = CreateHost(root, ("LogFile:Scope", "Run"));
        host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("probe").LogInformation("run-line");
        host.Dispose();
        Assert.Contains(ReadOwnLines(root), line => line.Contains("run-line", StringComparison.Ordinal));
    }

    [Fact]
    public void Redact_off_keeps_the_secret_and_redact_on_masks_it()
    {
        const string secret = "super-secret-value";
        var plain = NewRoot();
        using (var host = CreateHost(plain, ("Custom:ApiKey", secret)))
        {
            host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("probe").LogInformation("token {Token}", secret);
            host.Dispose();
        }

        Assert.Contains(ReadOwnLines(plain), line => line.Contains(secret, StringComparison.Ordinal));

        var masked = NewRoot();
        using (var host = CreateHost(masked, ("LogFile:Redact", "true"), ("Custom:ApiKey", secret)))
        {
            host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("probe").LogInformation("token {Token}", secret);
            host.Dispose();
        }

        var text = string.Join('\n', ReadOwnLines(masked));
        Assert.Contains("****", text, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_write_error_is_reported_once_and_does_not_fault_the_host()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var root = NewRoot();
        var logs = Path.Combine(root, "logs");
        using var host = CreateHost(root);
        var stderr = new StringWriter();
        var previous = Console.Error;
        Console.SetError(stderr);
        var mode = UnixFileMode.None;
        try
        {
            if (OperatingSystem.IsLinux())
            {
                mode = File.GetUnixFileMode(logs);
                File.SetUnixFileMode(logs, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            }

            host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("probe").LogInformation("denied");
            host.Dispose();
        }
        finally
        {
            Console.SetError(previous);
            if (OperatingSystem.IsLinux())
            {
                File.SetUnixFileMode(logs, mode);
            }
        }

        var reported = stderr.ToString();
        Assert.Contains("WorkerKit file log:", reported, StringComparison.Ordinal);
        Assert.Equal(1, CountOf(reported, "WorkerKit file log:"));
    }

    [Fact]
    public void Check_config_names_the_built_in_writer_and_none_when_file_logging_is_off()
    {
        using var enabled = CreateHost(NewRoot());
        var stdout = new StringWriter();
        var previous = Console.Out;
        Console.SetOut(stdout);
        int on;
        try
        {
            on = enabled.Services.GetRequiredService<CheckConfigHandler>().Execute();
        }
        finally
        {
            Console.SetOut(previous);
        }

        Assert.Equal(ExitCodes.Success, on);
        Assert.Contains("Log writer: built-in", stdout.ToString(), StringComparison.Ordinal);
        var location = enabled.Services.GetRequiredService<ILogFileLocation>();
        Assert.True(location.IsEnabled);
        Assert.Equal(ILogFileLocation.BuiltInWriter, location.Writer);
        Assert.Matches(location.FilePattern, "worker-20261217.json");
        Assert.Matches(location.FilePattern, "worker-20261217_001.json");
        Assert.DoesNotMatch(location.FilePattern, "notes.txt");

        using var disabled = CreateHost(NewRoot(), ("LogFile:Enabled", "false"));
        var disabledOut = new StringWriter();
        Console.SetOut(disabledOut);
        try
        {
            Assert.Equal(ExitCodes.Success, disabled.Services.GetRequiredService<CheckConfigHandler>().Execute());
        }
        finally
        {
            Console.SetOut(previous);
        }

        Assert.Contains("Log writer: none", disabledOut.ToString(), StringComparison.Ordinal);
        Assert.False(disabled.Services.GetRequiredService<ILogFileLocation>().IsEnabled);
        Assert.Empty(disabled.Services.GetServices<ILogFlusher>());
    }

    [Fact]
    public void Remove_worker_file_logging_drops_the_built_in_provider()
    {
        var root = NewRoot();
        var builder = WorkerHostBuilder.Create(
            [],
            contentRoot: root,
            environmentName: "Production",
            operatingSystemIntegration: false);
        builder.RemoveWorkerFileLogging();
        var custom = new CustomLocation();
        builder.Services.AddSingleton<ILogFileLocation>(custom);
        using var host = builder.Build();
        Assert.Same(custom, host.Services.GetRequiredService<ILogFileLocation>());
        Assert.DoesNotContain(
            host.Services.GetServices<ILoggerProvider>().Select(provider => provider.GetType().Name),
            name => name == "FileLoggerProvider");
        host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("probe").LogInformation("after-remove");
        host.Dispose();
        Assert.Empty(ReadOwnLines(root));
    }

    [Fact]
    public void An_existing_log_location_replaces_the_built_in_provider()
    {
        var root = NewRoot();
        var custom = new CustomLocation();
        using var host = CreateHost(root, configure: builder => builder.Services.AddSingleton<ILogFileLocation>(custom));
        host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("probe").LogInformation("custom");
        Assert.Same(custom, host.Services.GetRequiredService<ILogFileLocation>());
        host.Dispose();
        Assert.Empty(ReadOwnLines(root));
    }

    [Fact]
    public async Task Two_processes_append_intact_lines_and_a_held_lock_blocks_the_writer()
    {
        var root = NewRoot();
        var probe = ProbePath();
        var first = StartProbe(probe, root, 150, "alpha");
        var second = StartProbe(probe, root, 150, "beta");
        Assert.True(first.WaitForExit(20_000));
        Assert.True(second.WaitForExit(20_000));
        Assert.Equal(0, first.ExitCode);
        Assert.Equal(0, second.ExitCode);
        var lines = ReadOwnLines(root);
        Assert.Equal(300, lines.Count);
        var alpha = 0;
        var beta = 0;
        foreach (var line in lines)
        {
            var document = JsonDocument.Parse(line);
            var prefix = document.RootElement.GetProperty("Prefix").GetString();
            if (prefix == "alpha")
            {
                alpha++;
            }
            else if (prefix == "beta")
            {
                beta++;
            }
        }

        Assert.Equal(150, alpha);
        Assert.Equal(150, beta);

        var blocked = NewRoot();
        var logs = Path.Combine(blocked, "logs");
        Directory.CreateDirectory(logs);
        // macOS does not support FileStream.Lock; the writer takes an exclusive FileShare.None handle there.
        using var held = new FileStream(
            Path.Combine(logs, "worker-.lock"),
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            OperatingSystem.IsMacOS() ? FileShare.None : FileShare.ReadWrite);
        if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux())
        {
            held.Lock(0, 1);
        }

        var waiting = StartProbe(probe, blocked, 5, "locked");
        Assert.False(waiting.WaitForExit(400));
        if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux())
        {
            held.Unlock(0, 1);
        }
        else if (OperatingSystem.IsMacOS())
        {
            held.Dispose();
        }
        Assert.True(waiting.WaitForExit(15_000));
        Assert.Equal(0, waiting.ExitCode);
        Assert.Equal(5, ReadOwnLines(blocked).Count);
        foreach (var line in ReadOwnLines(blocked))
        {
            JsonDocument.Parse(line);
        }
    }

    private static string ProbePath()
    {
        var probe = Path.Combine(AppContext.BaseDirectory, "WorkerKit.FileLogProbe.dll");
        Assert.True(File.Exists(probe), probe);
        return probe;
    }

    private static Process StartHold(string probe, string lockPath, int milliseconds)
    {
        var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "dotnet",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            },
        };
        process.StartInfo.ArgumentList.Add("exec");
        process.StartInfo.ArgumentList.Add(probe);
        process.StartInfo.ArgumentList.Add("hold");
        process.StartInfo.ArgumentList.Add(lockPath);
        process.StartInfo.ArgumentList.Add(milliseconds.ToString());
        Assert.True(process.Start());
        return process;
    }

    private static Process StartProbe(string probe, string root, int count, string prefix)
    {
        var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "dotnet",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            },
        };
        process.StartInfo.ArgumentList.Add("exec");
        process.StartInfo.ArgumentList.Add(probe);
        process.StartInfo.ArgumentList.Add(root);
        process.StartInfo.ArgumentList.Add(count.ToString());
        process.StartInfo.ArgumentList.Add(prefix);
        Assert.True(process.Start());
        return process;
    }

    private static IHost CreateHost(
        string root,
        FakeTimeProvider? time = null,
        Action<IHostApplicationBuilder>? configure = null,
        params (string Key, string Value)[] settings)
    {
        return WorkerHostBuilder.Create(
            [],
            contentRoot: root,
            environmentName: "Production",
            operatingSystemIntegration: false,
            configure: builder =>
            {
                if (settings.Length > 0)
                {
                    builder.Configuration.AddInMemoryCollection(
                        settings.Select(setting => new KeyValuePair<string, string?>(setting.Key, setting.Value)));
                }

                if (time is not null)
                {
                    builder.Services.RemoveAll<TimeProvider>();
                    builder.Services.AddSingleton<TimeProvider>(time);
                }

                configure?.Invoke(builder);
            }).Build();
    }

    private static IHost CreateHost(string root, FakeTimeProvider time, string key, string value) =>
        CreateHost(root, time, null, (key, value));

    private static IHost CreateHost(string root, params (string Key, string Value)[] settings) =>
        CreateHost(root, null, null, settings);

    private static string NewRoot() => Directory.CreateTempSubdirectory("wk-file-log").FullName;

    private static List<string> ReadOwnLines(string root)
    {
        var logs = Path.Combine(root, "logs");
        if (!Directory.Exists(logs))
        {
            return [];
        }

        var lines = new List<string>();
        foreach (var file in Directory.EnumerateFiles(logs, "worker-*.json").OrderBy(path => path, StringComparer.Ordinal))
        {
            // The live writer holds FileAccess.Write. File.ReadAllLines opens with FileShare.Read,
            // which Windows rejects while that writer is still open.
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
            {
                if (line.Length > 0)
                {
                    lines.Add(line);
                }
            }
        }

        return lines;
    }

    private static JsonElement Find(IEnumerable<JsonElement> lines, string message)
    {
        foreach (var line in lines)
        {
            if (line.GetProperty("@m").GetString() == message)
            {
                return line;
            }
        }

        throw new Xunit.Sdk.XunitException("Missing log line " + message);
    }

    private static int CountOf(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }

    private sealed class MarkerCommand : IWorkerCommand
    {
        private readonly ILogger _logger;

        public MarkerCommand(ILogger<MarkerCommand> logger)
        {
            _logger = logger;
        }

        public static CommandSpec Spec { get; } = new("marker", "Log one line.");

        static bool IWorkerCommand.ValidateOptions => false;

        public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
        {
            _logger.LogInformation("stderr-log-marker");
            return Task.FromResult(ExitCodes.Success);
        }
    }

    private sealed class CustomLocation : ILogFileLocation
    {
        public bool IsEnabled => true;

        public string Directory => ".";

        public string FilePattern => "^unused$";

        public string Writer => "custom";
    }
}
