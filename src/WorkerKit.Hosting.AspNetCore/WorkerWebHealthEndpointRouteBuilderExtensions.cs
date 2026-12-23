using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using WorkerKit.Abstractions.Identity;
using WorkerKit.Abstractions.Instances;
using WorkerKit.Abstractions.Security;
using WorkerKit.Hosting.Health;

namespace WorkerKit.Hosting.AspNetCore;

/// <summary>
/// Maps WorkerKit health endpoints on an ASP.NET Core <see cref="IEndpointRouteBuilder"/>.
/// </summary>
public static class WorkerWebHealthEndpointRouteBuilderExtensions
{
    /// <summary>
    /// Maps WorkerKit Kestrel health endpoints: <c>{BasePath}</c> (all checks), and optionally
    /// <c>{BasePath}/live</c> (tag <c>"live"</c>), <c>{BasePath}/ready</c> (tag <c>"ready"</c>),
    /// and <c>{BasePath}/startup</c> (tag <c>"startup"</c>).
    /// </summary>
    /// <param name="endpoints">Endpoint route builder, such as <see cref="WebApplication"/>.</param>
    /// <param name="configure">
    /// Optional callback applied on top of <see cref="IOptions{WorkerWebHealthOptions}"/> bound from
    /// the <c>Health</c> configuration section.
    /// </param>
    /// <returns><paramref name="endpoints"/> for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="endpoints"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// Every mapped health endpoint calls <c>AllowAnonymous()</c> by default so applications using
    /// <c>UseAuthorization()</c> or a fallback authorization policy do not return HTTP 401 to Kubernetes
    /// or Docker health probes. Use <see cref="WorkerWebHealthOptions.RequireHosts"/> to restrict probes
    /// to an internal host or port.
    /// </remarks>
    public static IEndpointRouteBuilder MapWorkerKitHealth(
        this IEndpointRouteBuilder endpoints,
        Action<WorkerWebHealthOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var configured = endpoints.ServiceProvider.GetService<IOptions<WorkerWebHealthOptions>>()?.Value;
        var effective = (configured ?? new WorkerWebHealthOptions()).Clone();
        configure?.Invoke(effective);

        var basePath = WorkerWebHealthPathRegistry.NormalizeBasePath(effective.BasePath);
        endpoints.ServiceProvider.GetService<WorkerWebHealthPathRegistry>()?.Add(basePath);

        var prefix = basePath == "/" ? string.Empty : basePath.Value!;

        MapEndpoint(
            endpoints,
            basePath.Value!,
            predicate: static _ => true,
            degradedStatusCode: StatusCodes.Status200OK,
            effective);

        if (effective.MapLiveness)
        {
            MapEndpoint(
                endpoints,
                prefix + "/live",
                predicate: static registration => registration.Tags.Contains("live", StringComparer.OrdinalIgnoreCase),
                degradedStatusCode: StatusCodes.Status200OK,
                effective);
        }

        if (effective.MapReadiness)
        {
            MapEndpoint(
                endpoints,
                prefix + "/ready",
                predicate: static registration => registration.Tags.Contains("ready", StringComparer.OrdinalIgnoreCase),
                degradedStatusCode: StatusCodes.Status503ServiceUnavailable,
                effective);
        }

        if (effective.MapStartup)
        {
            MapEndpoint(
                endpoints,
                prefix + "/startup",
                predicate: static registration => registration.Tags.Contains("startup", StringComparer.OrdinalIgnoreCase),
                degradedStatusCode: StatusCodes.Status503ServiceUnavailable,
                effective);
        }

        return endpoints;
    }

    private static void MapEndpoint(
        IEndpointRouteBuilder endpoints,
        string pattern,
        Func<HealthCheckRegistration, bool> predicate,
        int degradedStatusCode,
        WorkerWebHealthOptions effective)
    {
        var options = new HealthCheckOptions
        {
            Predicate = predicate,
            ResultStatusCodes =
            {
                [HealthStatus.Healthy] = StatusCodes.Status200OK,
                [HealthStatus.Degraded] = degradedStatusCode,
                [HealthStatus.Unhealthy] = StatusCodes.Status503ServiceUnavailable,
            },
            ResponseWriter = (context, report) => WriteResponseAsync(context, report, effective),
        };

        var convention = endpoints.MapHealthChecks(pattern, options).AllowAnonymous();
        if (effective.RequireHosts is { Length: > 0 } hosts)
        {
            convention.RequireHost(hosts);
        }
    }

    private static Task WriteResponseAsync(HttpContext context, HealthReport report, WorkerWebHealthOptions effective)
    {
        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.Headers.CacheControl = "no-store";

        var instance = context.RequestServices.GetRequiredService<IInstanceContext>();
        var identity = context.RequestServices.GetRequiredService<WorkerAppIdentity>();
        var redactor = context.RequestServices.GetService<IRedactor>();
        var includeDetails = effective.DetailMode == HealthDetailMode.Detailed
            || effective.AllowDetailed?.Invoke(context) == true;

        var payload = HealthResponses.Serialize(report, instance.InstanceName, identity.Version, redactor, includeDetails);
        return context.Response.WriteAsync(payload, context.RequestAborted);
    }
}
