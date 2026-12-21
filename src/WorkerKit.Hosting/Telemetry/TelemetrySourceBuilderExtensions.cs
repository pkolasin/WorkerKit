using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace WorkerKit.Hosting.Telemetry;

/// <summary>
/// Registers connector <see cref="System.Diagnostics.ActivitySource"/> and meter names for <c>AddWorkerDefaults</c>.
/// </summary>
public static class TelemetrySourceBuilderExtensions
{
    /// <summary>
    /// Adds an <see cref="System.Diagnostics.ActivitySource"/> and meter name.
    /// <c>AddWorkerDefaults</c> subscribes to it when the command enables telemetry, and exports it
    /// when <c>OTEL_EXPORTER_OTLP_ENDPOINT</c> is set. Call this from <c>ConfigureHost</c>.
    /// </summary>
    /// <param name="builder">Host builder whose service collection stores <see cref="TelemetrySourceRegistry"/>.</param>
    /// <param name="name">Source and meter name. Leading and trailing white space is removed before it is stored.</param>
    /// <returns><paramref name="builder"/>, so calls can be chained.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> or <paramref name="name"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty or white space.</exception>
    public static IHostApplicationBuilder AddTelemetrySource(this IHostApplicationBuilder builder, string name)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        TelemetrySourceRegistry.GetOrCreate(builder.Services).Add(name.Trim());
        return builder;
    }

    /// <summary>
    /// Adds an <see cref="System.Diagnostics.ActivitySource"/> name.
    /// <c>AddWorkerDefaults</c> subscribes to it when the tracer provider is built, including when this
    /// call runs after <c>AddWorkerDefaults</c>.
    /// </summary>
    /// <param name="builder">Host builder whose service collection stores <see cref="TelemetrySourceRegistry"/>.</param>
    /// <param name="name">Activity source name. Leading and trailing white space is removed before it is stored.</param>
    /// <returns><paramref name="builder"/>, so calls can be chained.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> or <paramref name="name"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty or white space.</exception>
    public static IHostApplicationBuilder AddActivitySource(this IHostApplicationBuilder builder, string name)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddActivitySource(name);
        return builder;
    }

    /// <summary>
    /// Adds an <see cref="System.Diagnostics.ActivitySource"/> name.
    /// <c>AddWorkerDefaults</c> subscribes to it when the tracer provider is built, including when this
    /// call runs after <c>AddWorkerDefaults</c>.
    /// </summary>
    /// <param name="services">Service collection that stores <see cref="TelemetrySourceRegistry"/>.</param>
    /// <param name="name">Activity source name. Leading and trailing white space is removed before it is stored.</param>
    /// <returns><paramref name="services"/>, so calls can be chained.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="name"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty or white space.</exception>
    public static IServiceCollection AddActivitySource(this IServiceCollection services, string name)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        TelemetrySourceRegistry.GetOrCreate(services).AddActivitySource(name.Trim());
        return services;
    }

    /// <summary>
    /// Adds a meter name.
    /// <c>AddWorkerDefaults</c> subscribes to it when the meter provider is built, including when this
    /// call runs after <c>AddWorkerDefaults</c>.
    /// </summary>
    /// <param name="builder">Host builder whose service collection stores <see cref="TelemetrySourceRegistry"/>.</param>
    /// <param name="name">Meter name. Leading and trailing white space is removed before it is stored.</param>
    /// <returns><paramref name="builder"/>, so calls can be chained.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> or <paramref name="name"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty or white space.</exception>
    public static IHostApplicationBuilder AddMeter(this IHostApplicationBuilder builder, string name)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddMeter(name);
        return builder;
    }

    /// <summary>
    /// Adds a meter name.
    /// <c>AddWorkerDefaults</c> subscribes to it when the meter provider is built, including when this
    /// call runs after <c>AddWorkerDefaults</c>.
    /// </summary>
    /// <param name="services">Service collection that stores <see cref="TelemetrySourceRegistry"/>.</param>
    /// <param name="name">Meter name. Leading and trailing white space is removed before it is stored.</param>
    /// <returns><paramref name="services"/>, so calls can be chained.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="name"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty or white space.</exception>
    public static IServiceCollection AddMeter(this IServiceCollection services, string name)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        TelemetrySourceRegistry.GetOrCreate(services).AddMeter(name.Trim());
        return services;
    }

    /// <summary>
    /// Registers a callback that configures the worker <see cref="TracerProviderBuilder"/>.
    /// The callback is applied with the OpenTelemetry tracer provider, including when
    /// <c>AddWorkerDefaults</c> has already run.
    /// </summary>
    /// <param name="builder">Host builder whose services receive the callback.</param>
    /// <param name="configure">Callback invoked with the tracer provider builder.</param>
    /// <returns><paramref name="builder"/>, so calls can be chained.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> or <paramref name="configure"/> is null.</exception>
    public static IHostApplicationBuilder ConfigureWorkerTracing(
        this IHostApplicationBuilder builder,
        Action<TracerProviderBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.ConfigureWorkerTracing(configure);
        return builder;
    }

    /// <summary>
    /// Registers a callback that configures the worker <see cref="TracerProviderBuilder"/>.
    /// Delegates to <c>ConfigureOpenTelemetryTracerProvider</c>.
    /// </summary>
    /// <param name="services">Service collection that receives the callback.</param>
    /// <param name="configure">Callback invoked with the tracer provider builder.</param>
    /// <returns><paramref name="services"/>, so calls can be chained.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="configure"/> is null.</exception>
    public static IServiceCollection ConfigureWorkerTracing(
        this IServiceCollection services,
        Action<TracerProviderBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        services.ConfigureOpenTelemetryTracerProvider(configure);
        return services;
    }

    /// <summary>
    /// Registers a callback that configures the worker <see cref="MeterProviderBuilder"/>.
    /// The callback is applied with the OpenTelemetry meter provider, including when
    /// <c>AddWorkerDefaults</c> has already run.
    /// </summary>
    /// <param name="builder">Host builder whose services receive the callback.</param>
    /// <param name="configure">Callback invoked with the meter provider builder.</param>
    /// <returns><paramref name="builder"/>, so calls can be chained.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> or <paramref name="configure"/> is null.</exception>
    public static IHostApplicationBuilder ConfigureWorkerMetrics(
        this IHostApplicationBuilder builder,
        Action<MeterProviderBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.ConfigureWorkerMetrics(configure);
        return builder;
    }

    /// <summary>
    /// Registers a callback that configures the worker <see cref="MeterProviderBuilder"/>.
    /// Delegates to <c>ConfigureOpenTelemetryMeterProvider</c>.
    /// </summary>
    /// <param name="services">Service collection that receives the callback.</param>
    /// <param name="configure">Callback invoked with the meter provider builder.</param>
    /// <returns><paramref name="services"/>, so calls can be chained.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="configure"/> is null.</exception>
    public static IServiceCollection ConfigureWorkerMetrics(
        this IServiceCollection services,
        Action<MeterProviderBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        services.ConfigureOpenTelemetryMeterProvider(configure);
        return services;
    }
}
