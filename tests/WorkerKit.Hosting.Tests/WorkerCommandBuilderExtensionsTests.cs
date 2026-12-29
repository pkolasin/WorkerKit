using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace WorkerKit.Hosting.Tests;

public sealed class WorkerCommandBuilderExtensionsTests
{
    [Fact]
    public void IsWorkerModuleRegistered_follows_the_catalog_and_ignores_case()
    {
        var builder = Host.CreateApplicationBuilder();
        Assert.False(builder.IsWorkerModuleRegistered("billing"));

        builder.RegisterWorkerModule("Billing");

        Assert.True(builder.IsWorkerModuleRegistered("billing"));
        Assert.False(builder.IsWorkerModuleRegistered("other"));
        Assert.Throws<ArgumentException>(() => builder.IsWorkerModuleRegistered(" "));
    }

    [Fact]
    public void Queued_callbacks_run_in_order_when_the_catalog_is_attached()
    {
        var builder = Host.CreateApplicationBuilder();
        var order = new List<string>();

        builder.ConfigureWorkerCommands(_ => order.Add("first"));
        builder.ConfigureWorkerCommands(_ => order.Add("second"));
        Assert.Empty(order);

        var commands = WorkerCommands.Create([]).AttachHostBuilder(builder);

        Assert.Equal(["first", "second"], order);
        builder.ConfigureWorkerCommands(_ => order.Add("third"));
        Assert.Equal(["first", "second", "third"], order);
        Assert.NotNull(commands);
    }

    [Fact]
    public void Queued_callbacks_without_a_catalog_do_not_fail_the_host()
    {
        var builder = Host.CreateApplicationBuilder();
        var called = false;
        builder.ConfigureWorkerCommands(_ => called = true);
        builder.AddWorkerKit([]);

        using var host = builder.Build();

        Assert.False(called);
    }

    [Fact]
    public void Callback_from_ConfigureHost_of_a_classic_application_is_not_applied()
    {
        var called = false;
        var queued = false;
        var app = WorkerApp.CreateBuilder<WorkerCommandBuilderExtensionsTests>([]);
        app.ConfigureHost(builder =>
        {
            builder.ConfigureWorkerCommands(_ => called = true);
            queued = WorkerCommandConfiguratorState.Find(builder.Services)!.Pending.Count > 0;
        });

        using var host = app.BuildHost(environmentName: "Production", operatingSystemIntegration: false).Build();

        Assert.False(called);
        Assert.False(queued);
    }
}
