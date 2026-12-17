using Microsoft.Extensions.Diagnostics.HealthChecks;
using WorkerKit.Abstractions.Security;
using WorkerKit.Hosting.Cli;
using WorkerKit.Hosting.Health;
using WorkerKit.Testing;

namespace WorkerKit.Hosting.Tests;

public sealed class HealthCommandTests
{
    [Fact]
    public void Health_is_a_read_only_built_in_command()
    {
        var health = WorkerCommands.Create([]).Catalog.Find("health");

        Assert.NotNull(health);
        Assert.True(health.IsBuiltIn);
        Assert.True(health.Spec.AgentVisible);
        Assert.Equal(CommandRisk.ReadOnly, health.Spec.Risk);
        Assert.False(health.ValidateOptions);
        Assert.False(health.EnableTelemetry);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Healthy_and_degraded_exit_zero(bool json)
    {
        await using var healthy = Start();
        await Write(healthy, "Healthy");
        var healthyResult = await Run(healthy, json);
        Assert.Equal(HealthExitCodes.Ok, healthyResult.ExitCode);
        AssertStatus(healthyResult, json, "Healthy");

        await using var degraded = Start();
        await Write(degraded, "Degraded");
        var degradedResult = await Run(degraded, json);
        Assert.Equal(HealthExitCodes.Ok, degradedResult.ExitCode);
        AssertStatus(degradedResult, json, "Degraded");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unhealthy_missing_stale_and_unreadable_exit_non_zero(bool json)
    {
        await using var unhealthy = Start();
        await Write(unhealthy, "Unhealthy");
        var unhealthyResult = await Run(unhealthy, json);
        Assert.Equal(HealthExitCodes.Unhealthy, unhealthyResult.ExitCode);
        AssertFailure(unhealthyResult, json, "Unhealthy");

        await using var missing = Start();
        var missingResult = await Run(missing, json);
        Assert.Equal(HealthExitCodes.Missing, missingResult.ExitCode);
        AssertFailure(missingResult, json, "missing");

        await using var stale = Start();
        await Write(stale, "Healthy", stale.Time.GetUtcNow().AddHours(-1));
        var staleResult = await Run(stale, json);
        Assert.Equal(HealthExitCodes.Stale, staleResult.ExitCode);
        AssertFailure(staleResult, json, "stale");

        await using var unreadable = Start();
        await File.WriteAllTextAsync(Path.Combine(unreadable.InstanceDirectory, HealthReportFile.FileName), "{");
        var unreadableResult = await Run(unreadable, json);
        Assert.Equal(HealthExitCodes.Unreadable, unreadableResult.ExitCode);
        AssertFailure(unreadableResult, json, "could not be read");
    }

    [Fact]
    public async Task Json_output_redacts_a_secret_that_was_written_into_the_file()
    {
        const string secret = "super-secret-value";
        await using var tester = WorkerAppTester.Create<HealthCommandTests>()
            .UseSetting("Demo:Password", secret)
            .Build();
        var path = Path.Combine(tester.InstanceDirectory, HealthReportFile.FileName);
        var document = HealthReportFile.Create(
            Report("Healthy"),
            "default",
            "1.0.0",
            tester.Time.GetUtcNow(),
            60,
            new PlainRedactor());
        document.Entries[0].Description = "saw " + secret;
        await HealthReportFile.WriteAsync(path, document, CancellationToken.None);

        var result = await tester.RunCommandAsync("health", "--json");

        Assert.Equal(HealthExitCodes.Ok, result.ExitCode);
        Assert.Contains("****", result.StandardOutput, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, result.StandardOutput, StringComparison.Ordinal);
    }

    private static WorkerAppTester Start()
    {
        return WorkerAppTester.Create<HealthCommandTests>().Build();
    }

    private static Task<CommandCapture> Run(WorkerAppTester tester, bool json)
    {
        return json
            ? tester.RunCommandAsync("health", "--json")
            : tester.RunCommandAsync("health");
    }

    private static Task Write(WorkerAppTester tester, string status, DateTimeOffset? timestamp = null)
    {
        var document = HealthReportFile.Create(
            Report(status),
            "default",
            "1.0.0",
            timestamp ?? tester.Time.GetUtcNow(),
            60,
            new PlainRedactor());
        return HealthReportFile.WriteAsync(
            Path.Combine(tester.InstanceDirectory, HealthReportFile.FileName),
            document,
            CancellationToken.None);
    }

    private static HealthReport Report(string status)
    {
        var value = status switch
        {
            "Degraded" => HealthStatus.Degraded,
            "Unhealthy" => HealthStatus.Unhealthy,
            _ => HealthStatus.Healthy,
        };
        return new HealthReport(
            new Dictionary<string, HealthReportEntry>
            {
                ["self"] = new(value, "process is running", TimeSpan.FromMilliseconds(1), null, null),
            },
            TimeSpan.FromMilliseconds(1));
    }

    private static void AssertStatus(CommandCapture result, bool json, string status)
    {
        if (json)
        {
            var document = result.ReadJson();
            Assert.True(document.Ok);
            Assert.Equal(status, document.Data.GetProperty("status").GetString());
            Assert.Equal("self", document.Data.GetProperty("entries")[0].GetProperty("name").GetString());
            return;
        }

        Assert.Contains(status, result.StandardOutput, StringComparison.Ordinal);
        Assert.Contains("self", result.StandardOutput, StringComparison.Ordinal);
    }

    private static void AssertFailure(CommandCapture result, bool json, string text)
    {
        if (json)
        {
            var document = result.ReadJson();
            Assert.False(document.Ok);
            Assert.Equal(CommandErrorCodes.CommandFailed, document.ErrorCode);
            Assert.Contains(text, document.ErrorMessage, StringComparison.Ordinal);
            return;
        }

        Assert.Contains(text, result.StandardError, StringComparison.Ordinal);
    }

    private sealed class PlainRedactor : IRedactor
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
