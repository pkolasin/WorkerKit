using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using WorkerKit.Hosting.DependencyInjection;
using WorkerKit.Hosting.Health;

namespace WorkerKit.Hosting.Tests;

public sealed class WorkerHostKitTests
{
    [Fact]
    public void AddWorkerKit_registers_the_http_health_listener_by_default()
    {
        var root = Directory.CreateTempSubdirectory("wk-addkit-health-on").FullName;
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            ContentRootPath = root,
            EnvironmentName = "Production",
        });
        builder.AddWorkerKit([], options =>
        {
            options.ContentRoot = root;
            options.EnvironmentName = "Production";
            options.OperatingSystemIntegration = false;
        });

        Assert.Contains(builder.Services, descriptor => descriptor.ImplementationType == typeof(HealthEndpointWorker));
        Assert.Equal("default", builder.GetInstance().InstanceName);
    }

    [Fact]
    public void AddWorkerKit_skips_HealthEndpointWorker_when_HttpHealthListener_is_false()
    {
        var root = Directory.CreateTempSubdirectory("wk-addkit-health-off").FullName;
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            ContentRootPath = root,
            EnvironmentName = "Production",
        });
        builder.AddWorkerKit([], options =>
        {
            options.ContentRoot = root;
            options.EnvironmentName = "Production";
            options.OperatingSystemIntegration = false;
            options.HttpHealthListener = false;
        });

        Assert.DoesNotContain(builder.Services, descriptor => descriptor.ImplementationType == typeof(HealthEndpointWorker));
        using var host = builder.Build();
        Assert.DoesNotContain(
            host.Services.GetServices<IHostedService>(),
            service => service is HealthEndpointWorker);
    }

    [Fact]
    public void AddWorkerKitInfrastructure_honors_the_http_health_listener_flag()
    {
        var configuration = new ConfigurationBuilder().Build();
        var withListener = new ServiceCollection();
        withListener.AddWorkerKitInfrastructure(configuration, httpHealthListener: true);
        Assert.Contains(withListener, descriptor => descriptor.ImplementationType == typeof(HealthEndpointWorker));

        var withoutListener = new ServiceCollection();
        withoutListener.AddWorkerKitInfrastructure(configuration, httpHealthListener: false);
        Assert.DoesNotContain(withoutListener, descriptor => descriptor.ImplementationType == typeof(HealthEndpointWorker));
    }

    [Fact]
    public void WorkerHostBuilder_Create_still_registers_HealthEndpointWorker()
    {
        using var host = WorkerHostBuilder.Create(
            [],
            contentRoot: Directory.CreateTempSubdirectory("wk-create-health").FullName,
            environmentName: "Production",
            operatingSystemIntegration: false).Build();

        Assert.Contains(
            host.Services.GetServices<IHostedService>(),
            service => service is HealthEndpointWorker);
    }
}
