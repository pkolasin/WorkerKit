using WorkerKit.Abstractions.Identity;
using WorkerKit.Hosting.Cli;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Hosting;

namespace WorkerKit.Hosting.AspNetCore;

/// <summary>
/// Creates <see cref="WebApplicationBuilder"/> instances configured for WorkerKit deployments.
/// </summary>
public static class WorkerWebHost
{
    /// <summary>
    /// Creates a <see cref="WebApplicationBuilder"/> whose <see cref="WebApplicationOptions.ContentRootPath"/>
    /// defaults to <see cref="AppContext.BaseDirectory"/> so static assets and instance files resolve consistently
    /// under Windows Service and systemd, while preserving <c>ASPNETCORE_ENVIRONMENT</c>.
    /// </summary>
    /// <param name="args">Command-line arguments passed to the application.</param>
    /// <returns>The created <see cref="WebApplicationBuilder"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="args"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// The default applies only when <paramref name="args"/> does not specify <c>--contentRoot</c> (case-insensitive,
    /// with <c>--</c> or <c>/</c> prefix, as <c>--contentRoot=value</c> or <c>--contentRoot value</c>) and neither
    /// <c>ASPNETCORE_CONTENTROOT</c> nor <c>DOTNET_CONTENTROOT</c> is set to a non-empty value. Otherwise the content root
    /// is left to <see cref="WebApplication.CreateBuilder(WebApplicationOptions)"/>, which resolves it from the arguments
    /// or the environment variable. This lets <c>WebApplicationFactory&lt;TEntryPoint&gt;</c> and <c>UseContentRoot</c>
    /// point the application at the project directory.
    /// </remarks>
    public static WebApplicationBuilder CreateBuilder(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return CreateBuilder(new WebApplicationOptions
        {
            Args = args,
        });
    }

    /// <summary>
    /// Creates a <see cref="WebApplicationBuilder"/> from <paramref name="options"/>, defaulting
    /// <see cref="WebApplicationOptions.ContentRootPath"/> to <see cref="AppContext.BaseDirectory"/>
    /// when no content root is specified.
    /// </summary>
    /// <param name="options">Options passed to <see cref="WebApplication.CreateBuilder(WebApplicationOptions)"/>.</param>
    /// <returns>The created <see cref="WebApplicationBuilder"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// <see cref="AppContext.BaseDirectory"/> is used only when <see cref="WebApplicationOptions.ContentRootPath"/> is
    /// <see langword="null"/> or white space, <see cref="WebApplicationOptions.Args"/> does not specify <c>--contentRoot</c>
    /// (case-insensitive, with <c>--</c> or <c>/</c> prefix, as <c>--contentRoot=value</c> or <c>--contentRoot value</c>),
    /// and neither <c>ASPNETCORE_CONTENTROOT</c> nor <c>DOTNET_CONTENTROOT</c> is set to a non-empty value.
    /// Otherwise the content root is resolved by <see cref="WebApplication.CreateBuilder(WebApplicationOptions)"/>
    /// from <paramref name="options"/>, the arguments, or the environment variable.
    /// </remarks>
    public static WebApplicationBuilder CreateBuilder(WebApplicationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!string.IsNullOrWhiteSpace(options.ContentRootPath) || HasExplicitContentRoot(options.Args))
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

    private static bool HasExplicitContentRoot(string[]? args)
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ASPNETCORE_CONTENTROOT"))
            || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DOTNET_CONTENTROOT")))
        {
            return true;
        }

        if (args is null)
        {
            return false;
        }

        foreach (var arg in args)
        {
            if (arg == "--")
            {
                break;
            }

            if (arg is null || arg.Length < 2 || (arg[0] != '/' && !(arg[0] == '-' && arg[1] == '-')))
            {
                continue;
            }

            var key = arg.AsSpan(arg[0] == '/' ? 1 : 2);
            var separator = key.IndexOf('=');
            if (separator >= 0)
            {
                key = key[..separator];
            }

            if (key.Equals("contentRoot", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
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

    /// <summary>
    /// Runs <c>version</c> and <c>health</c> early, builds the application with <paramref name="build"/>,
    /// and dispatches the selected command through <see cref="WebApplicationExtensions.RunWorkerKitAsync"/>.
    /// </summary>
    /// <param name="args">Command-line arguments passed to the application.</param>
    /// <param name="build">
    /// Builds the application from the original arguments: creates the builder, adds WorkerKit and modules,
    /// calls <c>builder.Build()</c>, and configures the pipeline. It receives <paramref name="args"/> so it can
    /// keep command-specific configuration.
    /// </param>
    /// <param name="identity">
    /// Application identity used by the early <c>version</c> and <c>health</c> commands.
    /// When null, the identity of the entry assembly is used.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The exit code of the command. Return it from <c>Main</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="args"/> or <paramref name="build"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>
    /// An ASP.NET Core host builds its <see cref="WebApplication"/> in <c>Main</c>, before WorkerKit dispatches the command.
    /// When module registration or <c>builder.Build()</c> throws there, the process ends with an unhandled exception,
    /// even for <c>--help</c> or a command that does not use the failing module.
    /// This method catches an exception thrown by <paramref name="build"/>, writes
    /// <c>Host configuration failed: &lt;message&gt;</c> to standard error, and returns 1.
    /// With <c>--json</c>, it writes the JSON error document with code <c>command_failed</c> instead.
    /// </para>
    /// <para>
    /// <see cref="HostAbortedException"/> is rethrown unchanged, so <c>WebApplicationFactory&lt;TEntryPoint&gt;</c> can capture the host.
    /// Exceptions from <see cref="WebApplicationExtensions.RunWorkerKitAsync"/> are not changed.
    /// </para>
    /// <para>
    /// Modules should still avoid throwing during service registration because configuration is missing.
    /// Register the setting as options with a validator, and read it when the service is created or used.
    /// Then <c>--help</c> and commands that do not need the setting keep working, and a command that needs it reports the missing setting.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code>
    /// return await WorkerWebHost.RunAsync(args, args =>
    /// {
    ///     var builder = WorkerWebHost.CreateBuilder(args);
    ///     builder.AddWorkerKitWebHost(args);
    ///     var app = builder.Build();
    ///     app.MapWorkerKitHealth();
    ///     return app;
    /// });
    /// </code>
    /// </example>
    public static async Task<int> RunAsync(
        string[] args,
        Func<string[], WebApplication> build,
        WorkerAppIdentity? identity = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(build);

        if (await TryRunEarlyCommandAsync(args, identity, cancellationToken).ConfigureAwait(false) is { } earlyExit)
        {
            return earlyExit;
        }

        WebApplication app;
        try
        {
            app = build(args)
                ?? throw new InvalidOperationException("The build delegate returned null.");
        }
        catch (HostAbortedException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return WriteBuildFailure(args, exception);
        }

        return await app.RunWorkerKitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static int WriteBuildFailure(string[] args, Exception exception)
    {
        var message = "Host configuration failed: " + exception.Message;
        if (RequestsJson(args))
        {
            var json = "{\"ok\":false,\"error\":{\"code\":\"" + CommandErrorCodes.CommandFailed + "\",\"message\":"
                + System.Text.Json.JsonSerializer.Serialize(message)
                + "}}";
            Console.Out.WriteLine(json);
        }
        else
        {
            Console.Error.WriteLine(message);
        }

        return ExitCodes.Error;
    }

    private static bool RequestsJson(string[] args)
    {
        var json = false;
        foreach (var arg in args)
        {
            if (arg == "--")
            {
                break;
            }

            if (string.Equals(arg, "--json", StringComparison.OrdinalIgnoreCase)
                || string.Equals(arg, "--json=true", StringComparison.OrdinalIgnoreCase))
            {
                json = true;
            }
            else if (string.Equals(arg, "--json=false", StringComparison.OrdinalIgnoreCase))
            {
                json = false;
            }
        }

        return json;
    }
}
