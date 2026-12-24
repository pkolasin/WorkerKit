using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using WorkerKit.Hosting.AspNetCore;

namespace WorkerKit.AspNetCoreFactoryHost;

/// <summary>Marker service resolved by tests to prove the captured service provider is still alive.</summary>
public sealed class FactoryMarker;

/// <summary>Entry point used by <c>WebApplicationFactory&lt;Program&gt;</c>. It ends with <c>RunWorkerKitAsync()</c>.</summary>
public sealed class Program
{
    public static async Task<int> Main(string[] args)
    {
        var builder = WorkerWebHost.CreateBuilder(args);
        builder.AddWorkerKitWebHost(args, static options => options.OperatingSystemIntegration = false);
        builder.Services.AddSingleton<FactoryMarker>();

        var app = builder.Build();
        app.MapGet("/ping", () => "pong");
        app.MapWorkerKitHealth();

        return await app.RunWorkerKitAsync();
    }
}
