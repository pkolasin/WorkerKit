using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using WorkerKit.Abstractions.Options;
using WorkerKit.Hosting.Cli;
using WorkerKit.Hosting.Cli.Handlers;
using WorkerKit.Hosting.Validation;
using WorkerKit.Testing;

namespace WorkerKit.Hosting.Tests;

public sealed class OptionsValidationTests
{
    [Fact]
    public void Health_range_failures_keep_the_data_annotation_message()
    {
        var result = new HealthOptionsValidator().Validate(
            Options.DefaultName,
            new HealthOptions { PublisherPeriodSeconds = 0, FileStaleMultiplier = 1 });

        Assert.True(result.Failed);
        Assert.Contains(
            "DataAnnotation validation failed for 'HealthOptions' members: 'PublisherPeriodSeconds' with the error: 'Health:PublisherPeriodSeconds must be between 1 and 86400.'.",
            result.Failures);
        Assert.Contains(
            "DataAnnotation validation failed for 'HealthOptions' members: 'FileStaleMultiplier' with the error: 'Health:FileStaleMultiplier must be between 2 and 100.'.",
            result.Failures);
    }

    [Fact]
    public void Log_file_required_and_range_failures_keep_the_data_annotation_message()
    {
        var result = new LogFileOptionsValidator().Validate(
            Options.DefaultName,
            new LogFileOptions { Path = " ", RetainedFileCount = 0 });

        Assert.True(result.Failed);
        Assert.Contains(
            "DataAnnotation validation failed for 'LogFileOptions' members: 'Path' with the error: 'LogFile:Path is required.'.",
            result.Failures);
        Assert.Contains(
            "DataAnnotation validation failed for 'LogFileOptions' members: 'RetainedFileCount' with the error: 'LogFile:RetainedFileCount must be between 1 and 365.'.",
            result.Failures);
    }

    [Fact]
    public void Queue_range_failures_keep_the_data_annotation_message()
    {
        var result = new QueueWorkerOptionsValidator(new FixedHealth()).Validate(
            "demo",
            new QueueWorkerOptions { BatchSize = 0, MaxConcurrency = 0, MaxAttempts = 0 });

        Assert.True(result.Failed);
        Assert.Contains(
            "DataAnnotation validation failed for 'QueueWorkerOptions' members: 'BatchSize' with the error: 'Queue BatchSize must be between 1 and 10000.'.",
            result.Failures);
        Assert.Contains(
            "DataAnnotation validation failed for 'QueueWorkerOptions' members: 'MaxConcurrency' with the error: 'Queue MaxConcurrency must be between 1 and 100.'.",
            result.Failures);
        Assert.Contains(
            "DataAnnotation validation failed for 'QueueWorkerOptions' members: 'MaxAttempts' with the error: 'Queue MaxAttempts must be between 1 and 100.'.",
            result.Failures);
    }

    [Fact]
    public void Check_config_reports_the_health_range_failure()
    {
        var output = new RecordingOutput();
        var root = Directory.CreateTempSubdirectory("wk-options-check").FullName;
        using var host = WorkerHostBuilder.Create(
            [],
            contentRoot: root,
            environmentName: "Production",
            configure: builder =>
            {
                builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Health:PublisherPeriodSeconds"] = "0",
                });
                builder.Services.AddSingleton<ICommandOutput>(output);
            }).Build();

        var code = host.Services.GetRequiredService<CheckConfigHandler>().Execute();

        Assert.Equal(ExitCodes.Error, code);
        Assert.Contains(output.Errors, line => line == "Configuration is invalid:");
        Assert.Contains(
            output.Errors,
            line => line.Contains(
                "DataAnnotation validation failed for 'HealthOptions' members: 'PublisherPeriodSeconds' with the error: 'Health:PublisherPeriodSeconds must be between 1 and 86400.'.",
                StringComparison.Ordinal));
    }

    [Fact]
    public async Task Startup_rejects_an_invalid_log_file_path()
    {
        var root = Directory.CreateTempSubdirectory("wk-options-start").FullName;
        using var host = WorkerHostBuilder.Create(
            ["run"],
            contentRoot: root,
            environmentName: "Production",
            configure: builder =>
            {
                builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["LogFile:Path"] = "",
                    ["LogFile:Enabled"] = "false",
                });
            }).Build();

        var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());
        Assert.Contains(
            "DataAnnotation validation failed for 'LogFileOptions' members: 'Path' with the error: 'LogFile:Path is required.'.",
            exception.Failures);
    }

    [Fact]
    public async Task Check_config_json_reports_invalid_configuration()
    {
        await using var tester = WorkerAppTester.Create<OptionsValidationTests>()
            .UseSetting("Health:PublisherPeriodSeconds", "0")
            .Build();

        var failed = await tester.RunCommandAsync("check-config", "--json");
        var error = failed.ReadJson();

        Assert.Equal(ExitCodes.Error, failed.ExitCode);
        Assert.False(error.Ok);
        Assert.Equal(CommandErrorCodes.InvalidConfiguration, error.ErrorCode);
        Assert.Contains("Configuration is invalid", error.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("Health:PublisherPeriodSeconds must be between 1 and 86400.", error.ErrorMessage, StringComparison.Ordinal);
    }

    private sealed class FixedHealth : IOptionsMonitor<HealthOptions>
    {
        public HealthOptions CurrentValue { get; } = new();

        public HealthOptions Get(string? name) => CurrentValue;

        public IDisposable? OnChange(Action<HealthOptions, string?> listener) => null;
    }
}
