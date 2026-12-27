using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace WorkerKit.Hosting.AspNetCore;

/// <summary>
/// A self-contained ASP.NET Core module that registers services, CLI commands, and HTTP endpoints
/// on a WorkerKit web application.
/// </summary>
public interface IWebWorkerModule
{
    /// <summary>Unique module name used in <see cref="IWorkerModuleCatalog"/> and the <c>modules</c> CLI command.</summary>
    string Name { get; }

    /// <summary>Optional short description shown in <see cref="IWorkerModuleCatalog"/> and the <c>modules</c> CLI command.</summary>
    string? Description => null;

    /// <summary>Module version shown by the <c>modules</c> command. The default is <see langword="null"/>.</summary>
    string? Version => null;

    /// <summary>Root command groups the module adds, shown by the <c>modules</c> command. The default is <see langword="null"/>.</summary>
    IReadOnlyList<string>? CommandGroups => null;

    /// <summary>Health check name prefixes the module uses, shown by the <c>modules</c> command. The default is <see langword="null"/>.</summary>
    IReadOnlyList<string>? HealthCheckPrefixes => null;

    /// <summary>Configured worker type names the module registers with <c>AddConfiguredWorkers</c>, shown by the <c>modules</c> command. The default is <see langword="null"/>.</summary>
    IReadOnlyList<string>? WorkerTypes => null;

    /// <summary>Registers services, configuration, health checks, and CLI commands for this module.</summary>
    /// <param name="builder">The ASP.NET Core application builder.</param>
    /// <param name="commands">The WorkerKit command catalog for this host.</param>
    void Configure(WebApplicationBuilder builder, WorkerCommands commands);

    /// <summary>Maps HTTP endpoints for this module when <see cref="WebWorkerModuleExtensions.MapWebModules"/> is called.</summary>
    /// <param name="endpoints">Endpoint route builder, such as <see cref="WebApplication"/>.</param>
    void MapEndpoints(IEndpointRouteBuilder endpoints);
}
