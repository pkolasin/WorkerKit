using Microsoft.AspNetCore.Builder;
using WorkerKit.Abstractions.Identity;
using WorkerKit.Hosting.AspNetCore;
using WorkerKit.Samples.AspNetCoreHost.Modules.Catalog;
using WorkerKit.Samples.AspNetCoreHost.Modules.Diagnostics;

namespace WorkerKit.Samples.AspNetCoreHost;

/// <summary>
/// Reference ASP.NET Core host built on <see cref="WorkerWebHost"/>: CLI commands run before Kestrel,
/// health endpoints are served by Kestrel, and both module styles share one module catalog.
/// </summary>
public sealed class Program
{
    public static async Task<int> Main(string[] args)
    {
        var builder = WorkerWebHost.CreateBuilder(args);
        builder.AddWorkerKitWebHost(args, static options =>
        {
            options.Identity = WorkerAppIdentity.Create(
                typeof(Program).Assembly,
                name: "AspNetCoreHost",
                serviceName: "WorkerKitAspNetCoreHost",
                envPrefix: "ASPNETCOREHOST");
        });

        // Extension-method module style.
        builder.AddCatalogModule();

        // Class-based web module style.
        builder.AddWebModule<DiagnosticsWebModule>();

        var app = builder.Build();

        app.MapWorkerKitHealth();
        app.MapCatalogEndpoints();
        app.MapWebModules();

        return await app.RunWorkerKitAsync();
    }
}
