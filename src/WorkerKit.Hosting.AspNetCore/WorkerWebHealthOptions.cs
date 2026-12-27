using Microsoft.AspNetCore.Http;

namespace WorkerKit.Hosting.AspNetCore;

/// <summary>
/// Options controlling the Kestrel health endpoints mapped by
/// <see cref="WorkerWebHealthEndpointRouteBuilderExtensions.MapWorkerKitHealth"/>.
/// Bound from the <c>Health</c> configuration section by <see cref="WorkerWebHostBuilderExtensions.AddWorkerKitWebHost"/>.
/// </summary>
public sealed class WorkerWebHealthOptions
{
    /// <summary>
    /// Base route prefix for health endpoints. Defaults to <c>"/health"</c>.
    /// </summary>
    public string BasePath { get; set; } = "/health";

    /// <summary>
    /// When <see langword="true"/>, maps <c>{BasePath}/live</c> filtered to checks tagged <c>"live"</c>.
    /// Defaults to <see langword="true"/>.
    /// </summary>
    public bool MapLiveness { get; set; } = true;

    /// <summary>
    /// When <see langword="true"/>, maps <c>{BasePath}/ready</c> filtered to checks tagged <c>"ready"</c>.
    /// Defaults to <see langword="true"/>.
    /// </summary>
    public bool MapReadiness { get; set; } = true;

    /// <summary>
    /// When <see langword="true"/>, maps <c>{BasePath}/startup</c> filtered to checks tagged <c>"startup"</c>.
    /// Defaults to <see langword="false"/>.
    /// </summary>
    public bool MapStartup { get; set; }

    /// <summary>
    /// When <see langword="true"/>, <see cref="WorkerWebHealthEndpointRouteBuilderExtensions.MapWorkerKitHealth"/>
    /// also maps the worker status endpoint at <see cref="StatusPath"/>. Default is <see langword="false"/>.
    /// </summary>
    public bool MapStatus { get; set; }

    /// <summary>Route path for the worker status endpoint mapped by <see cref="WorkerWebHealthEndpointRouteBuilderExtensions.MapWorkerKitStatus"/>. Default is <c>/status</c>.</summary>
    public string StatusPath { get; set; } = "/status";

    /// <summary>
    /// Controls whether health responses include per-check <c>entries</c>.
    /// Defaults to <see cref="HealthDetailMode.SummaryOnly"/>.
    /// </summary>
    public HealthDetailMode DetailMode { get; set; } = HealthDetailMode.SummaryOnly;

    /// <summary>
    /// Optional per-request callback that allows detailed output for a specific <see cref="HttpContext"/>
    /// even when <see cref="DetailMode"/> is <see cref="HealthDetailMode.SummaryOnly"/>.
    /// </summary>
    public Func<HttpContext, bool>? AllowDetailed { get; set; }

    /// <summary>
    /// Optional host patterns passed to <c>RequireHost</c> on every mapped health endpoint
    /// (for example to restrict health probes to a management host or port).
    /// </summary>
    public string[]? RequireHosts { get; set; }

    internal WorkerWebHealthOptions Clone() => new()
    {
        BasePath = BasePath,
        MapLiveness = MapLiveness,
        MapReadiness = MapReadiness,
        MapStartup = MapStartup,
        DetailMode = DetailMode,
        AllowDetailed = AllowDetailed,
        RequireHosts = RequireHosts is null ? null : [.. RequireHosts],
    };
}
