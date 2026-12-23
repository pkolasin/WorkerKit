using WorkerKit.Hosting.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using WorkerKit.Hosting;
using WorkerKit.Hosting.DependencyInjection;
using WorkerKit.Hosting.Telemetry;

namespace WorkerKit.Samples.AspNetCoreHost.Modules.Catalog;

/// <summary>
/// Extension-method module style: plain extension methods register the module, its services,
/// telemetry sources, health check, CLI group, and HTTP endpoints.
/// </summary>
public static class CatalogModuleExtensions
{
    /// <summary>Activity source and meter name of the catalog module.</summary>
    public const string TelemetryName = "WorkerKit.Samples.AspNetCoreHost.Catalog";

    /// <summary>Registers the catalog module on the web application builder.</summary>
    /// <param name="builder">The web application builder, after <c>AddWorkerKitWebHost</c>.</param>
    /// <returns><paramref name="builder"/>.</returns>
    public static WebApplicationBuilder AddCatalogModule(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        // Writes into the same IWorkerModuleCatalog as class-based modules. Idempotent by name.
        builder.RegisterWorkerModule(new WorkerModuleDescriptor(
            "catalog",
            "Product catalog served over HTTP.",
            Version: null,
            CommandGroups: ["catalog"],
            HealthCheckPrefixes: ["catalog:"]));

        builder.Services.AddValidatedOptions<CatalogOptions>(
            builder.Configuration.GetSection(CatalogOptions.SectionName));

        ((IHostApplicationBuilder)builder).AddActivitySource(TelemetryName);
        ((IHostApplicationBuilder)builder).AddMeter(TelemetryName);

        builder.Services.AddHealthChecks()
            .AddCheck<CatalogStoreHealthCheck>("catalog:store", tags: ["ready"]);

        builder.ConfigureWorkerCommands(static commands =>
            commands.AddGroup("catalog", "Inspect the catalog and mapped HTTP routes.", static group =>
            {
                group.Add<CatalogRoutesCommand>();
            }));

        return builder;
    }

    /// <summary>Maps the catalog HTTP endpoints.</summary>
    /// <param name="endpoints">The endpoint route builder.</param>
    /// <returns><paramref name="endpoints"/>.</returns>
    public static IEndpointRouteBuilder MapCatalogEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        endpoints.MapGet("/catalog", (IOptions<CatalogOptions> options) => Results.Ok(new
        {
            store = options.Value.StoreName,
            items = options.Value.ItemCount,
        }));

        endpoints.MapGet("/catalog/{id:int}", (int id, IOptions<CatalogOptions> options) =>
            id >= 1 && id <= options.Value.ItemCount
                ? Results.Ok(new { id, name = $"Item {id}" })
                : Results.NotFound());

        return endpoints;
    }
}
