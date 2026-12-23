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
}
