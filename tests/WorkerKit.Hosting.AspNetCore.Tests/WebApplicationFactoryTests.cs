using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using WorkerKit.AspNetCoreFactoryHost;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace WorkerKit.Hosting.AspNetCore.Tests;

public sealed class WebApplicationFactoryTests
{
    [Fact]
    public async Task WebApplicationFactory_starts_the_entry_point_and_serves_requests()
    {
        await using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient();

        var ping = await client.GetAsync("/ping");
        Assert.Equal(HttpStatusCode.OK, ping.StatusCode);
        Assert.Equal("pong", await ping.Content.ReadAsStringAsync());

        var health = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);

        // The service provider captured by the factory must still be alive after the entry point was aborted.
        Assert.NotNull(factory.Services.GetRequiredService<FactoryMarker>());
    }

    [Fact]
    public async Task Parallel_WebApplicationFactory_instances_do_not_race_on_the_instance_lock()
    {
        var factories = Enumerable.Range(0, 4)
            .Select(_ => new WebApplicationFactory<Program>())
            .ToArray();
        try
        {
            var responses = await Task.WhenAll(factories.Select(factory => Task.Run(async () =>
            {
                using var client = factory.CreateClient();
                return await client.GetAsync("/ping");
            })));

            Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        }
        finally
        {
            foreach (var factory in factories)
            {
                await factory.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task RunWorkerKitAsync_still_disposes_the_application_after_a_cli_command()
    {
        using var dir = new TempInstanceDir();
        string[] args = ["modules", "--instance-dir", dir.Path];
        var builder = WorkerWebHost.CreateBuilder(args);
        builder.AddWorkerKitWebHost(args, static options => options.OperatingSystemIntegration = false);
        builder.Services.AddSingleton<FactoryMarker>();
        var app = builder.Build();
        var marker = app.Services.GetRequiredService<FactoryMarker>();
        Assert.NotNull(marker);

        var (exitCode, _, _) = await TestServerHelper.CaptureConsoleAsync(() => app.RunWorkerKitAsync());

        Assert.Equal(0, exitCode);
        Assert.Throws<ObjectDisposedException>(() => app.Services.GetRequiredService<FactoryMarker>());
    }
}
