using WorkerKit.Abstractions.Identity;
using WorkerKit.Hosting.Cli;
using Microsoft.AspNetCore.Builder;

namespace WorkerKit.Hosting.AspNetCore;

/// <summary>
/// Creates <see cref="WebApplicationBuilder"/> instances configured for WorkerKit deployments.
/// </summary>
public static class WorkerWebHost
{
    /// <summary>
    /// Creates a <see cref="WebApplicationBuilder"/> with <see cref="WebApplicationOptions.ContentRootPath"/>
    /// set to <see cref="AppContext.BaseDirectory"/> so static assets and instance files resolve consistently
    /// under Windows Service and systemd, while preserving <c>ASPNETCORE_ENVIRONMENT</c>.
    /// </summary>
    /// <param name="args">Command-line arguments passed to the application.</param>
    /// <returns>The created <see cref="WebApplicationBuilder"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="args"/> is <see langword="null"/>.</exception>
    public static WebApplicationBuilder CreateBuilder(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ContentRootPath = AppContext.BaseDirectory,
        });
    }

    /// <summary>
    /// Creates a <see cref="WebApplicationBuilder"/> from <paramref name="options"/>, defaulting
    /// <see cref="WebApplicationOptions.ContentRootPath"/> to <see cref="AppContext.BaseDirectory"/>
    /// when it is not already set.
    /// </summary>
    /// <param name="options">Options passed to <see cref="WebApplication.CreateBuilder(WebApplicationOptions)"/>.</param>
    /// <returns>The created <see cref="WebApplicationBuilder"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    public static WebApplicationBuilder CreateBuilder(WebApplicationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!string.IsNullOrWhiteSpace(options.ContentRootPath))
        {
            return WebApplication.CreateBuilder(options);
        }

        return WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = options.Args,
            EnvironmentName = options.EnvironmentName,
            ApplicationName = options.ApplicationName,
            ContentRootPath = AppContext.BaseDirectory,
            WebRootPath = options.WebRootPath,
        });
    }

    /// <summary>
    /// Runs <c>version</c> (<c>--version</c>) or <c>health</c> without creating a <see cref="WebApplicationBuilder"/>.
    /// Call it at the start of <c>Main</c>, before <see cref="CreateBuilder(string[])"/>, so these commands work even when
    /// application startup would fail, for example in a container <c>HEALTHCHECK</c> when certificates or a database are missing.
    /// </summary>
    /// <param name="args">Command-line arguments passed to the application.</param>
    /// <param name="identity">
    /// Application identity, the same one passed to <see cref="WorkerWebHostBuilderExtensions.AddWorkerKitWebHost"/>.
    /// When null, the identity of the entry assembly is used.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// The exit code when <c>version</c> or <c>health</c> was handled; return it from <c>Main</c>.
    /// <see langword="null"/> when the arguments select another command, including <c>help</c>, <c>--help</c>,
    /// <c>modules</c>, <c>check-config</c>, and application commands. Continue with the normal startup in that case.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="args"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// <c>help</c> and <c>--help</c> are not handled here because listing commands needs the application command tree.
    /// They, and every other CLI command, run through <see cref="WebApplicationExtensions.RunWorkerKitAsync"/> after
    /// <c>builder.Build()</c>. <c>health</c> reads configuration from <see cref="AppContext.BaseDirectory"/>.
    /// </remarks>
    /// <example>
    /// <code>
    /// if (await WorkerWebHost.TryRunEarlyCommandAsync(args, identity) is { } earlyExit)
    /// {
    ///     return earlyExit;
    /// }
    /// </code>
    /// </example>
    public static Task<int?> TryRunEarlyCommandAsync(
        string[] args,
        WorkerAppIdentity? identity = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        return WorkerEarlyCommands.TryRunAsync(args, identity, AppContext.BaseDirectory, cancellationToken);
    }
}
