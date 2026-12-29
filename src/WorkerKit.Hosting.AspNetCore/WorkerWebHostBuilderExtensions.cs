using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using WorkerKit.Hosting.Cli;
using Microsoft.Extensions.Options;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using WorkerKit.Hosting.Telemetry;

namespace WorkerKit.Hosting.AspNetCore;

/// <summary>
/// Registers WorkerKit hosting services, CLI commands, and ASP.NET Core integration on a <see cref="WebApplicationBuilder"/>.
/// </summary>
public static class WorkerWebHostBuilderExtensions
{
    /// <summary>
    /// Applies WorkerKit host setup to <paramref name="builder"/> for an ASP.NET Core web application.
    /// <see cref="WorkerHostOptions.HttpHealthListener"/> is always set to <see langword="false"/> so Kestrel
    /// owns HTTP health endpoints and <c>HealthEndpointWorker</c> is never registered.
    /// <see cref="WorkerHostOptions.EnableTelemetry"/> defaults to <see langword="true"/> here, so ASP.NET Core
    /// instrumentation and the <c>AddActivitySource</c>, <c>AddMeter</c>, <c>ConfigureWorkerTracing</c>, and
    /// <c>ConfigureWorkerMetrics</c> hooks are active unless the callback sets it to <see langword="false"/>.
    /// OTLP export still happens only when <c>OTEL_EXPORTER_OTLP_ENDPOINT</c> or the equivalent configuration is set.
    /// </summary>
    /// <param name="builder">The ASP.NET Core application builder.</param>
    /// <param name="args">Command-line arguments used for instance resolution and CLI dispatch.</param>
    /// <param name="configureOptions">Optional callback to configure <see cref="WorkerHostOptions"/>.</param>
    /// <returns><paramref name="builder"/> for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> or <paramref name="args"/> is <see langword="null"/>.</exception>
    public static WebApplicationBuilder AddWorkerKitWebHost(
        this WebApplicationBuilder builder,
        string[] args,
        Action<WorkerHostOptions>? configureOptions = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(args);

        var options = new WorkerHostOptions
        {
            HttpHealthListener = false,
            EnableTelemetry = true,
        };
        configureOptions?.Invoke(options);
        options.HttpHealthListener = false;

        ApplyCliConsoleRouting(builder.Services, args);

        ((IHostApplicationBuilder)builder).AddWorkerKit(args, hostOptions =>
        {
            hostOptions.ContentRoot = options.ContentRoot;
            hostOptions.EnvironmentName = options.EnvironmentName;
            hostOptions.EnableTelemetry = options.EnableTelemetry;
            hostOptions.Identity = options.Identity;
            hostOptions.OperatingSystemIntegration = options.OperatingSystemIntegration;
            hostOptions.HttpHealthListener = false;
        });

        builder.Services.AddOptions<WorkerWebHealthOptions>()
            .BindConfiguration("Health");
        builder.Services.TryAddSingleton<WorkerWebHealthPathRegistry>();

        var state = WorkerWebHostState.GetOrCreate(builder.Services);
        state.Args = args;
        if (state.Commands is null)
        {
            var commands = WorkerCommands.Create(args, options.Identity).AttachHostBuilder(builder);
            state.Commands = commands;
            builder.Services.TryAddSingleton(commands);
            builder.Services.TryAddSingleton(commands.Catalog);
        }

        if (options.EnableTelemetry)
        {
            builder.ConfigureWorkerTracing(tracing =>
            {
                tracing.AddAspNetCoreInstrumentation(asp =>
                {
                    asp.Filter = static httpContext =>
                    {
                        var healthOptions = httpContext.RequestServices.GetService<IOptions<WorkerWebHealthOptions>>()?.Value;
                        var configuredBasePath = WorkerWebHealthPathRegistry.NormalizeBasePath(healthOptions?.BasePath);
                        var registry = httpContext.RequestServices.GetService<WorkerWebHealthPathRegistry>();
                        if (registry is not null)
                        {
                            return !registry.IsHealthPath(httpContext.Request.Path, configuredBasePath);
                        }

                        return !httpContext.Request.Path.StartsWithSegments(configuredBasePath, StringComparison.OrdinalIgnoreCase);
                    };
                });
            });

            builder.ConfigureWorkerMetrics(metrics =>
            {
                metrics.AddAspNetCoreInstrumentation();
            });
        }

        return builder;
    }

    /// <summary>
    /// The web host is built before the selected command is known, so console routing for CLI commands is decided
    /// from <paramref name="args"/> here. CLI commands send console logs to standard error, and <c>--json</c> also
    /// suppresses console log output so standard output carries only the JSON document. The routing stays active for
    /// the rest of the async flow, because the host is built and the command runs after this method returns.
    /// </summary>
    private static void ApplyCliConsoleRouting(IServiceCollection services, string[] args)
    {
        if (WebCommandLine.IsRun(args))
        {
            return;
        }

        var state = WorkerWebHostState.GetOrCreate(services);
        if (state.ConsoleRoutingApplied)
        {
            return;
        }

        state.ConsoleRoutingApplied = true;
        _ = ConsoleLogRouting.RouteToStandardError();
        if (WebCommandLine.HasJson(args))
        {
            _ = ConsoleLogRouting.SuppressConsoleLogging();
        }
    }

    /// <summary>
    /// Returns the <see cref="WorkerCommands"/> catalog registered on <paramref name="builder"/> by
    /// <see cref="AddWorkerKitWebHost"/>.
    /// </summary>
    /// <param name="builder">The ASP.NET Core application builder.</param>
    /// <returns>The <see cref="WorkerCommands"/> catalog for this web host.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException"><see cref="AddWorkerKitWebHost"/> has not been called on <paramref name="builder"/>.</exception>
    public static WorkerCommands GetWorkerCommands(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var state = WorkerWebHostState.Find(builder.Services);
        if (state?.Commands is not { } commands)
        {
            throw new InvalidOperationException(
                "WorkerKit web host commands are not registered. Call builder.AddWorkerKitWebHost(args) first.");
        }

        return commands;
    }

    /// <summary>
    /// Configures the <see cref="WorkerCommands"/> catalog for <paramref name="builder"/>.
    /// When called before <see cref="AddWorkerKitWebHost"/>, the callback is queued and invoked once
    /// <see cref="AddWorkerKitWebHost"/> registers the command catalog.
    /// </summary>
    /// <remarks>
    /// A host built by a <c>WorkerAppBuilder</c> command (<c>ConfigureHost</c> or <c>UseHostBuilder</c>)
    /// is created after the command was selected. A callback on such a builder is not applied and a warning is logged.
    /// The warning is written to standard error through a temporary console logger and does not reach the host's logging, such as the file log or Serilog.
    /// </remarks>
    /// <param name="builder">The ASP.NET Core application builder.</param>
    /// <param name="configure">Callback that adds commands or groups to <see cref="WorkerCommands"/>.</param>
    /// <returns><paramref name="builder"/> for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> or <paramref name="configure"/> is <see langword="null"/>.</exception>
    public static WebApplicationBuilder ConfigureWorkerCommands(
        this WebApplicationBuilder builder,
        Action<WorkerCommands> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);

        ((IHostApplicationBuilder)builder).ConfigureWorkerCommands(configure);
        return builder;
    }
}
