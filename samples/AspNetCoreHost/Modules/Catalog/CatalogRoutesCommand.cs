using Microsoft.AspNetCore.Routing;
using WorkerKit.Abstractions.Commands;
using WorkerKit.Hosting.Cli;

namespace WorkerKit.Samples.AspNetCoreHost.Modules.Catalog;

/// <summary>
/// Lists the HTTP routes mapped by the application. Runs against the built <see cref="WebApplication"/>
/// without starting Kestrel or acquiring the instance lock, and reads the mapped endpoints from
/// <see cref="EndpointDataSource"/>.
/// </summary>
public sealed class CatalogRoutesCommand(
    EndpointDataSource endpoints,
    ICommandOutput output) : IWorkerCommand
{
    public static CommandSpec Spec { get; } = new CommandSpec(
        "routes",
        "List the HTTP routes mapped by the web host without starting Kestrel.")
        .ForAgents(CommandRisk.ReadOnly);

    public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
    {
        _ = args;
        cancellationToken.ThrowIfCancellationRequested();

        var routes = endpoints.Endpoints
            .OfType<RouteEndpoint>()
            .Select(static endpoint => new RouteInfo(
                Methods: endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.ToArray() ?? [],
                Pattern: "/" + (endpoint.RoutePattern.RawText ?? string.Empty).TrimStart('/'),
                Name: endpoint.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName
                    ?? endpoint.DisplayName))
            .OrderBy(static route => route.Pattern, StringComparer.Ordinal)
            .ThenBy(static route => string.Join(",", route.Methods), StringComparer.Ordinal)
            .ToArray();

        var result = new RoutesResult(routes.Length, routes);
        output.WriteResult(
            result,
            AspNetCoreHostJsonContext.Default.RoutesResult,
            static value => value.Routes.Count == 0
                ? "No routes are mapped."
                : string.Join(
                    Environment.NewLine,
                    value.Routes.Select(static route =>
                        $"{(route.Methods.Count == 0 ? "*" : string.Join(",", route.Methods)),-8} {route.Pattern}")));

        return Task.FromResult(ExitCodes.Success);
    }
}

/// <summary>One mapped HTTP route.</summary>
public sealed record RouteInfo(IReadOnlyList<string> Methods, string Pattern, string? Name);

/// <summary>Result of <c>catalog routes</c>.</summary>
public sealed record RoutesResult(int Count, IReadOnlyList<RouteInfo> Routes);
