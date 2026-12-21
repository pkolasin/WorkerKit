using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using WorkerKit.Hosting.Configuration;
using WorkerKit.Hosting.DependencyInjection;
using WorkerKit.Hosting.Validation;
using WorkerKit.Hosting.Workers;
using WorkerKit.Testing;

namespace WorkerKit.Hosting.Tests;

public sealed class ScheduledWorkerOptionsTests
{
    [Fact]
    public void Bind_reads_scheduled_worker_settings_without_reflection()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Cron"] = "15 0 3 * * *",
                ["TimeZone"] = "Europe/Prague",
                ["IncludeSeconds"] = "true",
                ["Enabled"] = "false",
                ["RunOnStartup"] = "true",
            })
            .Build();
        var options = new ScheduledWorkerOptions();

        OptionsBinding.Bind(options, configuration);

        Assert.Equal("15 0 3 * * *", options.Cron);
        Assert.Equal("Europe/Prague", options.TimeZone);
        Assert.True(options.IncludeSeconds);
        Assert.False(options.Enabled);
        Assert.True(options.RunOnStartup);
        var schedule = options.BuildSchedule();
        Assert.Equal("Europe/Prague", schedule.TimeZone.Id);
        Assert.True(schedule.IncludeSeconds);
    }

    [Fact]
    public void Validator_rejects_empty_cron_invalid_syntax_unknown_timezone_and_unreachable_dates()
    {
        var validator = new ScheduledWorkerOptionsValidator();

        var empty = validator.Validate("nightly", new ScheduledWorkerOptions { Cron = " " });
        Assert.True(empty.Failed);
        Assert.Contains(empty.Failures, failure => failure.Contains("Scheduled:nightly:Cron is required.", StringComparison.Ordinal));

        var syntax = validator.Validate("nightly", new ScheduledWorkerOptions { Cron = "not a cron" });
        Assert.True(syntax.Failed);
        Assert.Contains(syntax.Failures, failure => failure.Contains("Scheduled:nightly:Cron", StringComparison.Ordinal));

        var zone = validator.Validate("nightly", new ScheduledWorkerOptions { Cron = "0 3 * * *", TimeZone = "Not/AZone" });
        Assert.True(zone.Failed);
        Assert.Contains(zone.Failures, failure => failure.Contains("Unknown time zone", StringComparison.Ordinal));

        var unreachable = validator.Validate("nightly", new ScheduledWorkerOptions { Cron = "0 0 30 2 *" });
        Assert.True(unreachable.Failed);
        Assert.Contains(unreachable.Failures, failure => failure.Contains("no next occurrence", StringComparison.Ordinal));

        var valid = validator.Validate("nightly", new ScheduledWorkerOptions { Cron = "0 3 * * *" });
        Assert.True(valid.Succeeded);
    }

    [Fact]
    public async Task Check_config_and_startup_validation_catch_invalid_scheduled_options()
    {
        await AssertCheckConfigFails("Scheduled:nightly:Cron", " ");
        await AssertCheckConfigFails("Scheduled:nightly:Cron", "not a cron");
        await AssertCheckConfigFails("Scheduled:nightly:TimeZone", "Not/AZone", cron: "0 3 * * *");
        await AssertCheckConfigFails("Scheduled:nightly:Cron", "0 0 30 2 *");
    }

    [Fact]
    public void StartupValidation_reports_the_same_scheduled_failures()
    {
        using var provider = BuildProvider("0 0 30 2 *", "UTC");
        var failures = StartupValidation.GetFailures(provider);

        Assert.Contains(failures, failure => failure.Contains("no next occurrence", StringComparison.Ordinal));
    }

    private static async Task AssertCheckConfigFails(string key, string value, string cron = "0 3 * * *")
    {
        await using var tester = WorkerAppTester.Create<ScheduledWorkerOptionsTests>()
            .ConfigureHost(builder => builder.AddScheduledWorker<OptionsWorker>("nightly"))
            .UseSetting("Scheduled:nightly:Cron", key.EndsWith("Cron", StringComparison.Ordinal) ? value : cron)
            .UseSetting("Scheduled:nightly:TimeZone", "UTC")
            .UseSetting(key, value)
            .Build();

        var capture = await tester.RunCommandAsync("check-config");
        Assert.Equal(1, capture.ExitCode);
        Assert.Contains("Configuration is invalid", capture.StandardError, StringComparison.Ordinal);
    }

    private static ServiceProvider BuildProvider(string cron, string timeZone)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Scheduled:nightly:Cron"] = cron,
                ["Scheduled:nightly:TimeZone"] = timeZone,
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddScheduledWorker<OptionsWorker>(configuration, "nightly");
        return services.BuildServiceProvider();
    }

    private sealed class OptionsWorker : ScheduledWorker
    {
        private readonly IOptionsMonitor<ScheduledWorkerOptions> _options;

        public OptionsWorker(WorkerContext context, IOptionsMonitor<ScheduledWorkerOptions> options)
            : base(context)
        {
            _options = options;
        }

        protected override string WorkerName => "nightly";

        protected override CronSchedule Schedule => _options.Get(WorkerName).BuildSchedule();

        protected override bool IsEnabled => _options.Get(WorkerName).Enabled;

        protected override bool RunOnStartup => _options.Get(WorkerName).RunOnStartup;

        protected override Task<int> RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken) =>
            Task.FromResult(0);
    }
}
