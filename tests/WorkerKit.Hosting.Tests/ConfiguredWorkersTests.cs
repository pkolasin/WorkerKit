using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using WorkerKit.Abstractions.Workers;
using WorkerKit.Hosting.DependencyInjection;
using WorkerKit.Hosting.Workers;

namespace WorkerKit.Hosting.Tests;

public sealed class ConfiguredWorkersTests
{
    [Fact]
    public async Task Multiple_configured_instances_run_concurrently_and_disabled_instance_reports_Disabled()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Workers:Instances:listener-a:Type"] = "echo-listener",
                ["Workers:Instances:listener-a:Enabled"] = "true",
                ["Workers:Instances:listener-a:Port"] = "5001",
                ["Workers:Instances:listener-b:Type"] = "echo-listener",
                ["Workers:Instances:listener-b:Enabled"] = "true",
                ["Workers:Instances:listener-b:Port"] = "5002",
                ["Workers:Instances:listener-c:Type"] = "echo-listener",
                ["Workers:Instances:listener-c:Enabled"] = "false",
                ["Workers:Instances:listener-c:Port"] = "5003",
            })
            .Build();

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddLogging();
        services.AddWorkerKitInfrastructure(config, httpHealthListener: false);
        services.AddConfiguredWorkers(config, types =>
        {
            types.Add(
                "echo-listener",
                ctx => new EchoListenerWorker(ctx),
                section => int.TryParse(section["Port"], out var p) && p > 0 ? [] : ["Port must be a positive integer."]);
        });

        await using var sp = services.BuildServiceProvider();
        var host = ActivatorUtilities.CreateInstance<ConfiguredWorkerHost>(sp);
        var registry = sp.GetRequiredService<IWorkerStatusRegistry>();

        await host.StartAsync(CancellationToken.None);
        try
        {
            await WaitUntilAsync(() =>
                registry.TryGet("listener-a", out var a) && a.State == WorkerState.Running && a.Details.ContainsKey("port") &&
                registry.TryGet("listener-b", out var b) && b.State == WorkerState.Running && b.Details.ContainsKey("port") &&
                registry.TryGet("listener-c", out var c) && c.State == WorkerState.Disabled,
                TimeSpan.FromSeconds(5));

            Assert.True(registry.TryGet("listener-a", out var sa));
            Assert.Equal("echo-listener", sa.Type);
            Assert.Equal("5001", sa.Details["port"]);

            Assert.True(registry.TryGet("listener-b", out var sb));
            Assert.Equal("echo-listener", sb.Type);
            Assert.Equal("5002", sb.Details["port"]);

            Assert.True(registry.TryGet("listener-c", out var sc));
            Assert.Equal(WorkerState.Disabled, sc.State);
        }
        finally
        {
            await host.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public void Validator_rejects_missing_type_unknown_type_invalid_restart_unknown_keys_and_custom_errors()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Workers:Instances:no-type:Enabled"] = "true",
                ["Workers:Instances:bad-type:Type"] = "unknown-kind",
                ["Workers:Instances:bad-restart:Type"] = "simple",
                ["Workers:Instances:bad-restart:Restart:InitialDelay"] = "00:01:00",
                ["Workers:Instances:bad-restart:Restart:MaxDelay"] = "00:00:05",
                ["Workers:Instances:bad-restart:Restart:UnknownKey"] = "1",
                ["Workers:Instances:extra-key:Type"] = "simple",
                ["Workers:Instances:extra-key:UnexpectedSetting"] = "oops",
                ["Workers:Instances:bad-custom:Type"] = "validated",
                ["Workers:Instances:bad-custom:Port"] = "not-a-number",
                ["Workers:Instances:static-collision:Type"] = "simple",
            })
            .Build();

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddLogging();
        services.AddWorkerKitInfrastructure(config, httpHealthListener: false);
        services.AddContinuousWorker<StaticCollisionWorker>(config, "static-collision");
        services.AddConfiguredWorkers(config, types =>
        {
            types.Add("simple", ctx => new EchoListenerWorker(ctx));
            types.Add(
                "validated",
                ctx => new EchoListenerWorker(ctx),
                section => int.TryParse(section["Port"], out var p) && p > 0 ? [] : ["Port must be positive."]);
        });

        using var sp = services.BuildServiceProvider();
        var validator = sp.GetRequiredService<IValidateOptions<ConfiguredWorkersOptions>>();
        var options = sp.GetRequiredService<IOptions<ConfiguredWorkersOptions>>();

        var ex = Assert.Throws<OptionsValidationException>(() => _ = options.Value);
        var joined = string.Join(Environment.NewLine, ex.Failures);
        Assert.Contains("no-type:Type is required", joined, StringComparison.Ordinal);
        Assert.Contains("bad-type:Type 'unknown-kind' is not registered", joined, StringComparison.Ordinal);
        Assert.Contains("MaxDelay must be greater than or equal to InitialDelay", joined, StringComparison.Ordinal);
        Assert.Contains("UnknownKey is not a recognized Restart option", joined, StringComparison.Ordinal);
        Assert.Contains("UnexpectedSetting is not a recognized key", joined, StringComparison.Ordinal);
        Assert.Contains("Port must be positive", joined, StringComparison.Ordinal);
        Assert.Contains("collides with a statically registered continuous worker", joined, StringComparison.Ordinal);
    }

    private static async Task WaitUntilAsync(Func<bool> predicate, TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (!predicate() && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(10);
        }
    }

    private sealed class EchoListenerWorker : ContinuousWorker
    {
        private readonly string? _port;

        public EchoListenerWorker(ConfiguredWorkerContext context)
            : base(context.Services.GetRequiredService<WorkerContext>(), context.Name)
        {
            _port = context.Configuration["Port"];
        }

        protected override Task RunAsync(CancellationToken cancellationToken)
        {
            if (_port is not null)
            {
                SetDetail("port", _port);
            }

            ReportActivity();
            return Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }
    }

    private sealed class StaticCollisionWorker(WorkerContext context) : ContinuousWorker(context, "static-collision")
    {
        protected override Task RunAsync(CancellationToken cancellationToken) => Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
    }
}
