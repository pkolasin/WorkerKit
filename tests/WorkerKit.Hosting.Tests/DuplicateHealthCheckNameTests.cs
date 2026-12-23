using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using WorkerKit.Hosting.Cli;
using WorkerKit.Hosting.Cli.Handlers;
using WorkerKit.Testing;

namespace WorkerKit.Hosting.Tests;

public sealed class DuplicateHealthCheckNameTests
{
    [Fact]
    public async Task Startup_fails_when_two_health_checks_share_a_name()
    {
        var root = Directory.CreateTempSubdirectory("wk-dup-health").FullName;
        using var host = WorkerHostBuilder.Create(
            ["run"],
            contentRoot: root,
            environmentName: "Production",
            configure: builder => builder.Services.AddHealthChecks()
                .AddCheck("idp:db", () => HealthCheckResult.Healthy())
                .AddCheck("idp:db", () => HealthCheckResult.Healthy())).Build();

        var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());

        Assert.Contains(exception.Failures, failure => failure.Contains("Duplicate health check names", StringComparison.Ordinal));
        Assert.Contains(exception.Failures, failure => failure.Contains("'idp:db'", StringComparison.Ordinal));
    }

    [Fact]
    public void Check_config_fails_when_health_check_names_differ_only_by_case()
    {
        var root = Directory.CreateTempSubdirectory("wk-dup-health-config").FullName;
        var output = new RecordingOutput();
        using var host = WorkerHostBuilder.Create(
            [],
            contentRoot: root,
            environmentName: "Production",
            configure: builder =>
            {
                builder.Services.AddSingleton<ICommandOutput>(output);
                builder.Services.AddHealthChecks()
                    .AddCheck("Core:Db", () => HealthCheckResult.Healthy())
                    .AddCheck("core:db", () => HealthCheckResult.Healthy());
            }).Build();

        var code = host.Services.GetRequiredService<CheckConfigHandler>().Execute();

        Assert.Equal(ExitCodes.Error, code);
        Assert.Contains(output.Errors, line => line == "Configuration is invalid:");
        Assert.Contains(output.Errors, line => line.Contains("Duplicate health check names", StringComparison.Ordinal)
            && line.Contains("core:db", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Check_config_command_reports_duplicate_health_check_names_as_invalid_configuration()
    {
        await using var tester = WorkerAppTester.Create<DuplicateHealthCheckNameTests>()
            .ConfigureServices(services => services.AddHealthChecks()
                .AddCheck("workers", () => HealthCheckResult.Healthy()))
            .Build();

        var failed = await tester.RunCommandAsync("check-config");

        Assert.Equal(ExitCodes.Error, failed.ExitCode);
        Assert.Contains("Duplicate health check names", failed.StandardError, StringComparison.Ordinal);
        Assert.Contains("'workers'", failed.StandardError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Distinct_prefixed_health_check_names_start_cleanly()
    {
        var root = Directory.CreateTempSubdirectory("wk-dup-health-ok").FullName;
        using var host = WorkerHostBuilder.Create(
            ["run"],
            contentRoot: root,
            environmentName: "Production",
            configure: builder => builder.Services.AddHealthChecks()
                .AddCheck("idp:db", () => HealthCheckResult.Healthy())
                .AddCheck("core:db", () => HealthCheckResult.Healthy())).Build();

        await host.StartAsync();
        var report = await host.Services.GetRequiredService<HealthCheckService>().CheckHealthAsync();
        await host.StopAsync();

        Assert.True(report.Entries.ContainsKey("idp:db"));
        Assert.True(report.Entries.ContainsKey("core:db"));
        Assert.Empty(StartupValidation.GetFailures(host.Services));
    }
}
