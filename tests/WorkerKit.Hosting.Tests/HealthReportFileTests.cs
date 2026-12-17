using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using WorkerKit.Abstractions.Identity;
using WorkerKit.Abstractions.Instances;
using WorkerKit.Abstractions.Options;
using WorkerKit.Abstractions.Security;
using WorkerKit.Hosting.Configuration;
using WorkerKit.Hosting.Health;
using WorkerKit.Hosting.Security;

namespace WorkerKit.Hosting.Tests;

public sealed class HealthReportFileTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Publisher_writes_a_redacted_report_and_leaves_no_temp_file()
    {
        var directory = Directory.CreateTempSubdirectory("wk-health");
        try
        {
            var previous = Path.Combine(directory.FullName, HealthReportFile.FileName);
            await File.WriteAllTextAsync(previous, "{\"status\":\"partial");
            var redactor = Redactor("super-secret-value");
            var publisher = Publisher(directory.FullName, redactor, Now);
            var report = new HealthReport(
                new Dictionary<string, HealthReportEntry>
                {
                    ["disk"] = new(
                        HealthStatus.Unhealthy,
                        "volume super-secret-value",
                        TimeSpan.FromMilliseconds(5),
                        new InvalidOperationException("exception-detail-should-not-appear"),
                        new Dictionary<string, object> { ["path"] = "/secret/data" }),
                    ["self"] = new(HealthStatus.Healthy, "process is running", TimeSpan.FromMilliseconds(2), null, null),
                },
                TimeSpan.FromMilliseconds(7));

            await publisher.PublishAsync(report, CancellationToken.None);

            Assert.Empty(Directory.GetFiles(directory.FullName, "*.tmp"));
            var json = await File.ReadAllTextAsync(previous);
            Assert.DoesNotContain("super-secret-value", json, StringComparison.Ordinal);
            Assert.DoesNotContain("exception-detail-should-not-appear", json, StringComparison.Ordinal);
            Assert.DoesNotContain("/secret/data", json, StringComparison.Ordinal);
            Assert.Contains("****", json, StringComparison.Ordinal);
            using var document = JsonDocument.Parse(json);
            Assert.Equal("Unhealthy", document.RootElement.GetProperty("status").GetString());
            Assert.Equal("2026-12-17T15:00:00.0000000Z", document.RootElement.GetProperty("timestamp").GetString());
            Assert.Equal(60, document.RootElement.GetProperty("publisherPeriodSeconds").GetInt32());
            Assert.Equal("probe", document.RootElement.GetProperty("instance").GetString());
            var entries = document.RootElement.GetProperty("entries");
            Assert.Equal(2, entries.GetArrayLength());
            Assert.Equal("disk", entries[0].GetProperty("name").GetString());
            Assert.Equal("self", entries[1].GetProperty("name").GetString());
            Assert.False(entries[0].TryGetProperty("exception", out _));
            Assert.False(entries[0].TryGetProperty("data", out _));

            var evaluation = HealthReportFile.Evaluate(previous, new HealthOptions(), Now);
            Assert.Equal(HealthReportFileKind.Fresh, evaluation.Kind);
            Assert.Equal(HealthExitCodes.Unhealthy, evaluation.ExitCode);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_file_is_stale_only_after_the_period_times_the_multiplier()
    {
        var options = new HealthOptions { PublisherPeriodSeconds = 60, FileStaleMultiplier = 3 };
        var path = WriteDocument(Now, "Healthy", 60);

        try
        {
            var fresh = HealthReportFile.Evaluate(path, options, Now.AddSeconds(180));
            Assert.Equal(HealthReportFileKind.Fresh, fresh.Kind);
            Assert.Equal(HealthExitCodes.Ok, fresh.ExitCode);

            var stale = HealthReportFile.Evaluate(path, options, Now.AddSeconds(180).AddTicks(1));
            Assert.Equal(HealthReportFileKind.Stale, stale.Kind);
            Assert.Equal(HealthExitCodes.Stale, stale.ExitCode);

            var future = HealthReportFile.Evaluate(path, options, Now.AddMinutes(-5));
            Assert.Equal(HealthReportFileKind.Fresh, future.Kind);
            Assert.Equal(TimeSpan.Zero, future.Age);

            Assert.Equal(HealthReportFileKind.Missing, HealthReportFile.Evaluate(path + ".absent", options, Now).Kind);
            File.WriteAllText(path, "{");
            Assert.Equal(HealthReportFileKind.Unreadable, HealthReportFile.Evaluate(path, options, Now).Kind);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void The_period_stored_in_the_file_is_the_one_that_is_scaled()
    {
        var options = new HealthOptions { PublisherPeriodSeconds = 10, FileStaleMultiplier = 2 };
        var path = WriteDocument(Now, "Degraded", 60);
        try
        {
            var evaluation = HealthReportFile.Evaluate(path, options, Now.AddSeconds(120));
            Assert.Equal(HealthReportFileKind.Fresh, evaluation.Kind);
            Assert.Equal(HealthExitCodes.Ok, evaluation.ExitCode);
            Assert.Equal(TimeSpan.FromSeconds(120), evaluation.StaleAfter);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string WriteDocument(DateTimeOffset timestamp, string status, int periodSeconds)
    {
        var path = Path.Combine(Path.GetTempPath(), "wk-health-" + Guid.NewGuid().ToString("N") + ".json");
        var statusValue = status switch
        {
            "Degraded" => HealthStatus.Degraded,
            "Unhealthy" => HealthStatus.Unhealthy,
            _ => HealthStatus.Healthy,
        };
        var report = new HealthReport(
            new Dictionary<string, HealthReportEntry>
            {
                ["self"] = new(statusValue, "process is running", TimeSpan.FromMilliseconds(1), null, null),
            },
            TimeSpan.FromMilliseconds(1));
        var document = HealthReportFile.Create(
            report,
            "probe",
            "1.2.3",
            timestamp,
            periodSeconds,
            new PassThroughRedactor());
        HealthReportFile.WriteAsync(path, document, CancellationToken.None).GetAwaiter().GetResult();
        return path;
    }

    private static FileHealthCheckPublisher Publisher(string directory, IRedactor redactor, DateTimeOffset now)
    {
        return new FileHealthCheckPublisher(
            new DirectoryInstance(directory),
            new FixedMonitor(new HealthOptions()),
            redactor,
            new FakeTimeProvider(now),
            WorkerAppIdentity.Create(typeof(HealthReportFileTests).Assembly, "Probe", "Probe", "PROBE"),
            NullLogger<FileHealthCheckPublisher>.Instance);
    }

    private static IRedactor Redactor(string secret)
    {
        var catalog = new OptionsSectionCatalog();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Demo:Password"] = secret,
        }).Build();
        return new ConfigurationRedactor(configuration, catalog);
    }

    private sealed class DirectoryInstance(string directory) : IInstanceContext
    {
        public string InstanceName => "probe";

        public string InstallDirectory => directory;

        public string InstanceDirectory => directory;

        public string LogDirectory => directory;

        public string DataDirectory => directory;

        public string TempDirectory => directory;

        public string ResolvePath(string path) => path;
    }

    private sealed class FixedMonitor(HealthOptions options) : IOptionsMonitor<HealthOptions>
    {
        public HealthOptions CurrentValue => options;

        public HealthOptions Get(string? name) => options;

        public IDisposable? OnChange(Action<HealthOptions, string?> listener) => null;
    }

    private sealed class PassThroughRedactor : IRedactor
    {
        public bool IsSecretKey(string key) => false;

        public void MarkKey(string key)
        {
        }

        public void MarkValue(string value)
        {
        }

        public string Mask(string? value) => value ?? "";

        public string Redact(string? text) => text ?? "";
    }
}
