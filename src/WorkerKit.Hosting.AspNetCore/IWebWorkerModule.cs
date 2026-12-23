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

    /// <summary>Registers services, configuration, health checks, and CLI commands for this module.</summary>
    /// <param name="builder">The ASP.NET Core application builder.</param>
    /// <param name="commands">The WorkerKit command catalog for this host.</param>
    void Configure(WebApplicationBuilder builder, WorkerCommands commands);

    /// <summary>Maps HTTP endpoints for this module when <see cref="WebWorkerModuleExtensions.MapWebModules"/> is called.</summary>
    /// <param name="endpoints">Endpoint route builder, such as <see cref="WebApplication"/>.</param>
    void MapEndpoints(IEndpointRouteBuilder endpoints);
}
