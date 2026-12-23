using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using WorkerKit.Hosting;
using WorkerKit.Hosting.AspNetCore;

namespace WorkerKit.Samples.AspNetCoreHost.Modules.Diagnostics;

/// <summary>
/// Class-based web module style: implements <see cref="IWebWorkerModule"/>, is registered with
/// <c>AddWebModule&lt;DiagnosticsWebModule&gt;()</c>, and maps its endpoints through <c>MapWebModules()</c>.
/// </summary>
public sealed class DiagnosticsWebModule : IWebWorkerModule
{
    /// <inheritdoc />
    public string Name => "diagnostics";

    /// <inheritdoc />
    public string? Description => "Build information and liveness for operators.";

    /// <inheritdoc />
    public void Configure(WebApplicationBuilder builder, WorkerCommands commands)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(commands);

        builder.Services.AddHealthChecks()
            .AddCheck("diagnostics:self", static () => HealthCheckResult.Healthy("Process is running."), tags: ["live"]);
    }

    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        endpoints.MapGet("/diagnostics/info", (IHostEnvironment environment) => Results.Ok(new
        {
            application = environment.ApplicationName,
            environment = environment.EnvironmentName,
            version = typeof(DiagnosticsWebModule).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
        }));
    }
}
