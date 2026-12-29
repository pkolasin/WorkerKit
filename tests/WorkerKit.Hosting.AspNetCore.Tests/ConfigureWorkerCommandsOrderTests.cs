using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using WorkerKit.Hosting;

namespace WorkerKit.Hosting.AspNetCore.Tests;

public sealed class ConfigureWorkerCommandsOrderTests
{
    [Fact]
    public void Callbacks_queued_through_both_overloads_keep_registration_order()
    {
        using var dir = new TempInstanceDir();
        string[] args = ["modules", "--instance-dir", dir.Path];
        var order = new List<string>();

        var builder = WorkerWebHost.CreateBuilder(args);
        builder.ConfigureWorkerCommands(_ => order.Add("web-before"));
        ((IHostApplicationBuilder)builder).ConfigureWorkerCommands(_ => order.Add("host-before"));
        Assert.Empty(order);

        builder.AddWorkerKitWebHost(args, options => options.OperatingSystemIntegration = false);
        Assert.Equal(["web-before", "host-before"], order);

        ((IHostApplicationBuilder)builder).ConfigureWorkerCommands(_ => order.Add("host-after"));
        builder.ConfigureWorkerCommands(_ => order.Add("web-after"));
        Assert.Equal(["web-before", "host-before", "host-after", "web-after"], order);
    }
}
