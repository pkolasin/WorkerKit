using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http.Resilience;
using WorkerKit.Abstractions.Options;
using WorkerKit.Hosting.DependencyInjection;
using WorkerKit.Hosting.Validation;

namespace WorkerKit.Hosting.Http;

/// <summary>Registers typed and named HTTP and REST clients that use the standard resilience handler.</summary>
public static class HttpClientRegistration
{
    /// <summary>
    /// Registers an AOT-compatible named <see cref="WorkerRestClient"/> and its underlying <see cref="HttpClient"/>.
    /// Options (including <see cref="HttpClientEndpointOptions.Auth"/>, <see cref="HttpClientEndpointOptions.Tls"/>,
    /// and <see cref="HttpClientEndpointOptions.Resilience"/>) are bound from <paramref name="section"/> without reflection
    /// and validated on startup and during <c>check-config</c>.
    /// Resolve via <see cref="IWorkerRestClientFactory.CreateClient(string)"/> or keyed DI (<c>[FromKeyedServices(name)] WorkerRestClient</c>).
    /// </summary>
    /// <param name="services">Service collection to update.</param>
    /// <param name="name">Logical client name.</param>
    /// <param name="section">Configuration section bound to <see cref="HttpClientEndpointOptions"/>.</param>
    /// <returns>The HTTP client builder for <paramref name="name"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="section"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is null, empty, or whitespace.</exception>
    public static IHttpClientBuilder AddRestClient(
        this IServiceCollection services,
        string name,
        IConfiguration section) =>
        AddRestClient(services, name, section, jsonContext: null);

    /// <summary>
    /// Registers an AOT-compatible named <see cref="WorkerRestClient"/> and its underlying <see cref="HttpClient"/>
    /// with a source-generated <see cref="JsonSerializerContext"/>.
    /// </summary>
    /// <param name="services">Service collection to update.</param>
    /// <param name="name">Logical client name.</param>
    /// <param name="section">Configuration section bound to <see cref="HttpClientEndpointOptions"/>.</param>
    /// <param name="jsonContext">Optional source-generated <see cref="JsonSerializerContext"/> for convenience overloads on <see cref="WorkerRestClient"/>.</param>
    /// <returns>The HTTP client builder for <paramref name="name"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="section"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is null, empty, or whitespace.</exception>
    public static IHttpClientBuilder AddRestClient(
        this IServiceCollection services,
        string name,
        IConfiguration section,
        JsonSerializerContext? jsonContext) =>
        AddRestClient(services, name, section, jsonContext, configureDefaults: null, configure: null);

    /// <summary>
    /// Registers an AOT-compatible named <see cref="WorkerRestClient"/> and its underlying <see cref="HttpClient"/>
    /// with a source-generated <see cref="JsonSerializerContext"/> and callbacks that adjust the bound options.
    /// </summary>
    /// <param name="services">Service collection to update.</param>
    /// <param name="name">Logical client name.</param>
    /// <param name="section">Configuration section bound to <see cref="HttpClientEndpointOptions"/>.</param>
    /// <param name="jsonContext">Optional source-generated <see cref="JsonSerializerContext"/> for convenience overloads on <see cref="WorkerRestClient"/>.</param>
    /// <param name="configureDefaults">Optional callback applied before <paramref name="section"/> is bound, so configured values override it. It runs again on every configuration reload.</param>
    /// <param name="configure">Optional callback applied after <paramref name="section"/> is bound and before validation.</param>
    /// <returns>The HTTP client builder for <paramref name="name"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="section"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is null, empty, or whitespace.</exception>
    public static IHttpClientBuilder AddRestClient(
        this IServiceCollection services,
        string name,
        IConfiguration section,
        JsonSerializerContext? jsonContext,
        Action<HttpClientEndpointOptions>? configureDefaults,
        Action<HttpClientEndpointOptions>? configure)
    {
        var builder = services.AddWorkerHttpClient(name, section, configureDefaults, configure);
        builder.ConfigureHttpClient(static client =>
        {
            if (client.DefaultRequestHeaders.Accept.Count == 0)
            {
                client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            }
        });

        services.TryAddSingleton<IWorkerRestClientFactory, WorkerRestClientFactory>();
        services.AddSingleton(new RestClientContextRegistration(name, jsonContext));
        services.AddKeyedTransient<WorkerRestClient>(name, (serviceProvider, _) =>
            serviceProvider.GetRequiredService<IWorkerRestClientFactory>().CreateClient(name));

        return builder;
    }

    /// <summary>
    /// Registers an AOT-compatible named <see cref="WorkerRestClient"/> and its underlying <see cref="HttpClient"/>
    /// with callbacks that adjust the bound options.
    /// </summary>
    /// <param name="services">Service collection to update.</param>
    /// <param name="name">Logical client name.</param>
    /// <param name="section">Configuration section bound to <see cref="HttpClientEndpointOptions"/>.</param>
    /// <param name="configureDefaults">Optional callback applied before <paramref name="section"/> is bound, so configured values override it. It runs again on every configuration reload.</param>
    /// <param name="configure">Optional callback applied after <paramref name="section"/> is bound and before validation.</param>
    /// <returns>The HTTP client builder for <paramref name="name"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="section"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is null, empty, or whitespace.</exception>
    public static IHttpClientBuilder AddRestClient(
        this IServiceCollection services,
        string name,
        IConfiguration section,
        Action<HttpClientEndpointOptions>? configureDefaults,
        Action<HttpClientEndpointOptions>? configure) =>
        AddRestClient(services, name, section, jsonContext: null, configureDefaults, configure);

    /// <summary>
    /// Registers a named <see cref="HttpClient"/> with the WorkerKit HTTP pipeline: options bound from <paramref name="section"/>
    /// without reflection and validated on startup and during <c>check-config</c>, TLS and client certificates, authentication,
    /// and the standard resilience handler.
    /// </summary>
    /// <param name="services">Service collection to update.</param>
    /// <param name="name">Logical client name.</param>
    /// <param name="section">Configuration section bound to <see cref="HttpClientEndpointOptions"/>.</param>
    /// <returns>The HTTP client builder for <paramref name="name"/>. Resolve the client with <c>IHttpClientFactory.CreateClient(name)</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="section"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is null, empty, or whitespace.</exception>
    /// <remarks>
    /// Unlike <see cref="AddRestClient(IServiceCollection, string, IConfiguration)"/>, this method does not register
    /// <see cref="WorkerRestClient"/> or <see cref="IWorkerRestClientFactory"/> and does not add a default <c>Accept: application/json</c> header.
    /// Handlers added to the returned builder run inside the resilience handler, once per attempt.
    /// Polly exceptions are translated outside the resilience handler: a timeout becomes <see cref="TaskCanceledException"/>
    /// with an inner <see cref="TimeoutException"/>, and an open circuit or a rejected rate-limiter lease becomes <see cref="HttpRequestException"/>.
    /// The original Polly exception stays in the inner chain. Cancellation requested by the caller is not changed.
    /// <see cref="HttpResilienceOptions.TotalRequestTimeoutSeconds"/> also covers reading the response body, including a read after <see cref="HttpCompletionOption.ResponseHeadersRead"/>.
    /// A legitimate response that is still being read when that limit expires times out. Use <see cref="AddStreamingClient{TClient, TImplementation, TOptions}"/> for long transfers.
    /// </remarks>
    public static IHttpClientBuilder AddWorkerHttpClient(
        this IServiceCollection services,
        string name,
        IConfiguration section) =>
        AddWorkerHttpClient(services, name, section, configureDefaults: null, configure: null);

    /// <summary>
    /// Registers a named <see cref="HttpClient"/> with the WorkerKit HTTP pipeline and callbacks that adjust the bound options.
    /// </summary>
    /// <param name="services">Service collection to update.</param>
    /// <param name="name">Logical client name.</param>
    /// <param name="section">Configuration section bound to <see cref="HttpClientEndpointOptions"/>.</param>
    /// <param name="configureDefaults">Optional callback applied before <paramref name="section"/> is bound, so configured values override it. It runs again on every configuration reload.</param>
    /// <param name="configure">Optional callback applied after <paramref name="section"/> is bound and before validation.</param>
    /// <returns>The HTTP client builder for <paramref name="name"/>. Resolve the client with <c>IHttpClientFactory.CreateClient(name)</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="section"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is null, empty, or whitespace.</exception>
    /// <remarks>
    /// This method does not register <see cref="WorkerRestClient"/> and does not add a default <c>Accept: application/json</c> header.
    /// When <see cref="HttpResilienceOptions.Enabled"/> is false after both callbacks, the resilience strategies, including the rate limiter, do nothing and
    /// <see cref="HttpClient.Timeout"/> is <see cref="HttpResilienceOptions.TotalRequestTimeoutSeconds"/>.
    /// </remarks>
    public static IHttpClientBuilder AddWorkerHttpClient(
        this IServiceCollection services,
        string name,
        IConfiguration section,
        Action<HttpClientEndpointOptions>? configureDefaults,
        Action<HttpClientEndpointOptions>? configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(section);

        if (section is IConfigurationSection { Path: { Length: > 0 } path })
        {
            services.RememberSection(path);
        }

        var optionsBuilder = services.AddOptions<HttpClientEndpointOptions>(name);
        if (configureDefaults is not null)
        {
            optionsBuilder.Configure(configureDefaults);
        }

        optionsBuilder
            .Configure(options => HttpClientEndpointOptionsBinder.Bind(section, options))
            .ValidateOnStart();
        if (configure is not null)
        {
            optionsBuilder.PostConfigure(configure);
        }

        services.AddSingleton<IOptionsChangeTokenSource<HttpClientEndpointOptions>>(
            new ConfigurationChangeTokenSource<HttpClientEndpointOptions>(name, section));
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidateOptions<HttpClientEndpointOptions>>(
                new HttpClientEndpointOptionsValidator<HttpClientEndpointOptions>(requireBaseAddress: true)));

        var builder = services.AddHttpClient(name, (serviceProvider, client) =>
        {
            var options = serviceProvider.GetRequiredService<IOptionsMonitor<HttpClientEndpointOptions>>().Get(name);
            ConfigureClientBase(client, options, requireBaseAddress: true);
        });

        builder.ConfigurePrimaryHttpMessageHandler(serviceProvider =>
        {
            var options = serviceProvider.GetRequiredService<IOptionsMonitor<HttpClientEndpointOptions>>().Get(name);
            var logger = serviceProvider.GetService<ILoggerFactory>()?.CreateLogger("WorkerKit.Hosting.Http.Tls");
            return HttpClientTlsHelper.CreatePrimaryHandler(options, logger, name);
        });

        // Registered first, so it is the outermost handler and sees the response body after the resilience handler returns.
        builder.AddHttpMessageHandler(serviceProvider =>
        {
            var monitor = serviceProvider.GetRequiredService<IOptionsMonitor<HttpClientEndpointOptions>>();
            var timeProvider = serviceProvider.GetService<TimeProvider>() ?? TimeProvider.System;
            return new HttpResponseDeadlineHandler(
                () =>
                {
                    var resilience = monitor.Get(name).Resilience;
                    return new HttpResponseDeadlineHandler.DeadlineSettings(
                        TimeSpan.FromSeconds(resilience.TotalRequestTimeoutSeconds),
                        resilience.Enabled);
                },
                timeProvider,
                pollyTimeoutWhenEnabled: false);
        });

        builder.AddHttpMessageHandler(serviceProvider =>
        {
            var monitor = serviceProvider.GetRequiredService<IOptionsMonitor<HttpClientEndpointOptions>>();
            return new HttpClientAuthHandler(() => monitor.Get(name));
        });

        builder.AddHttpMessageHandler(static () => new HttpResilienceExceptionHandler());

        builder.AddStandardResilienceHandler().Configure((resilience, serviceProvider) =>
        {
            var options = serviceProvider.GetRequiredService<IOptionsMonitor<HttpClientEndpointOptions>>().Get(name);
            ResilienceConfigurator.Apply(resilience, options.Resilience);
        });

        // Registered after the resilience handler, which sets HttpClient.Timeout to infinite.
        builder.ConfigureHttpClient((serviceProvider, client) =>
        {
            var options = serviceProvider.GetRequiredService<IOptionsMonitor<HttpClientEndpointOptions>>().Get(name);
            if (!options.Resilience.Enabled)
            {
                client.Timeout = TimeSpan.FromSeconds(options.Resilience.TotalRequestTimeoutSeconds);
            }
        });

        return builder;
    }

    /// <summary>
    /// Registers an AOT-compatible typed REST client <typeparamref name="TClient"/> backed by <typeparamref name="TImplementation"/>.
    /// <typeparamref name="TImplementation"/> injects <see cref="WorkerRestClient"/> (which also exposes <see cref="WorkerRestClient.HttpClient"/>).
    /// Options are bound from <paramref name="section"/> without reflection.
    /// </summary>
    /// <typeparam name="TClient">Client interface or type resolved by callers.</typeparam>
    /// <typeparam name="TImplementation">Implementation registered for <typeparamref name="TClient"/>.</typeparam>
    /// <param name="services">Service collection to update.</param>
    /// <param name="section">Configuration section bound to <see cref="HttpClientEndpointOptions"/>.</param>
    /// <returns>The HTTP client builder for <typeparamref name="TClient"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="section"/> is null.</exception>
    public static IHttpClientBuilder AddRestClient<
        TClient,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TImplementation>(
        this IServiceCollection services,
        IConfiguration section)
        where TClient : class
        where TImplementation : class, TClient =>
        AddRestClient<TClient, TImplementation>(services, section, jsonContext: null);

    /// <summary>
    /// Registers an AOT-compatible typed REST client <typeparamref name="TClient"/> backed by <typeparamref name="TImplementation"/>
    /// with a source-generated <see cref="JsonSerializerContext"/> and callbacks that adjust the bound options.
    /// </summary>
    /// <typeparam name="TClient">Client interface or type resolved by callers.</typeparam>
    /// <typeparam name="TImplementation">Implementation registered for <typeparamref name="TClient"/>.</typeparam>
    /// <param name="services">Service collection to update.</param>
    /// <param name="section">Configuration section bound to <see cref="HttpClientEndpointOptions"/>.</param>
    /// <param name="jsonContext">Optional source-generated <see cref="JsonSerializerContext"/>.</param>
    /// <param name="configureDefaults">Optional callback applied before <paramref name="section"/> is bound, so configured values override it. It runs again on every configuration reload.</param>
    /// <param name="configure">Optional callback applied after <paramref name="section"/> is bound and before validation.</param>
    /// <returns>The HTTP client builder for <typeparamref name="TClient"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="section"/> is null.</exception>
    public static IHttpClientBuilder AddRestClient<
        TClient,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TImplementation>(
        this IServiceCollection services,
        IConfiguration section,
        JsonSerializerContext? jsonContext,
        Action<HttpClientEndpointOptions>? configureDefaults,
        Action<HttpClientEndpointOptions>? configure)
        where TClient : class
        where TImplementation : class, TClient
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(section);

        var name = typeof(TClient).Name;
        var builder = services.AddRestClient(name, section, jsonContext, configureDefaults, configure);
        services.AddTransient<TClient>(serviceProvider =>
        {
            var restClient = serviceProvider.GetRequiredService<IWorkerRestClientFactory>().CreateClient(name);
            return ActivatorUtilities.CreateInstance<TImplementation>(serviceProvider, restClient);
        });

        return builder;
    }

    /// <summary>
    /// Registers an AOT-compatible typed REST client <typeparamref name="TClient"/> backed by <typeparamref name="TImplementation"/>
    /// with callbacks that adjust the bound options.
    /// </summary>
    /// <typeparam name="TClient">Client interface or type resolved by callers.</typeparam>
    /// <typeparam name="TImplementation">Implementation registered for <typeparamref name="TClient"/>.</typeparam>
    /// <param name="services">Service collection to update.</param>
    /// <param name="section">Configuration section bound to <see cref="HttpClientEndpointOptions"/>.</param>
    /// <param name="configureDefaults">Optional callback applied before <paramref name="section"/> is bound, so configured values override it. It runs again on every configuration reload.</param>
    /// <param name="configure">Optional callback applied after <paramref name="section"/> is bound and before validation.</param>
    /// <returns>The HTTP client builder for <typeparamref name="TClient"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="section"/> is null.</exception>
    public static IHttpClientBuilder AddRestClient<
        TClient,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TImplementation>(
        this IServiceCollection services,
        IConfiguration section,
        Action<HttpClientEndpointOptions>? configureDefaults,
        Action<HttpClientEndpointOptions>? configure)
        where TClient : class
        where TImplementation : class, TClient =>
        AddRestClient<TClient, TImplementation>(services, section, jsonContext: null, configureDefaults, configure);

    /// <summary>
    /// Registers an AOT-compatible typed REST client <typeparamref name="TClient"/> backed by <typeparamref name="TImplementation"/>
    /// with a source-generated <see cref="JsonSerializerContext"/>.
    /// </summary>
    /// <typeparam name="TClient">Client interface or type resolved by callers.</typeparam>
    /// <typeparam name="TImplementation">Implementation registered for <typeparamref name="TClient"/>.</typeparam>
    /// <param name="services">Service collection to update.</param>
    /// <param name="section">Configuration section bound to <see cref="HttpClientEndpointOptions"/>.</param>
    /// <param name="jsonContext">Optional source-generated <see cref="JsonSerializerContext"/>.</param>
    /// <returns>The HTTP client builder for <typeparamref name="TClient"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="section"/> is null.</exception>
    public static IHttpClientBuilder AddRestClient<
        TClient,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TImplementation>(
        this IServiceCollection services,
        IConfiguration section,
        JsonSerializerContext? jsonContext)
        where TClient : class
        where TImplementation : class, TClient
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(section);

        var name = typeof(TClient).Name;
        var builder = services.AddRestClient(name, section, jsonContext);
        services.AddTransient<TClient>(serviceProvider =>
        {
            var restClient = serviceProvider.GetRequiredService<IWorkerRestClientFactory>().CreateClient(name);
            return ActivatorUtilities.CreateInstance<TImplementation>(serviceProvider, restClient);
        });

        return builder;
    }

    /// <summary>
    /// Registers a typed <see cref="IHttpClientFactory"/> client and the standard resilience handler.
    /// Options, including retry, timeout, circuit breaker, auth, and TLS, come from <paramref name="section"/>.
    /// Typed clients are transient: resolve them from a scope, not from a singleton.
    /// <see cref="HttpClient.Timeout"/> is infinite because the resilience handler owns the timeouts. When <see cref="HttpResilienceOptions.Enabled"/> is false, the resilience strategies, including the rate limiter, do nothing and <see cref="HttpClient.Timeout"/> is <see cref="HttpResilienceOptions.TotalRequestTimeoutSeconds"/>.
    /// </summary>
    /// <typeparam name="TClient">Client type resolved by callers.</typeparam>
    /// <typeparam name="TImplementation">Implementation registered for <typeparamref name="TClient"/>.</typeparam>
    /// <typeparam name="TOptions">Endpoint options bound from <paramref name="section"/>.</typeparam>
    /// <param name="services">Service collection to update.</param>
    /// <param name="section">Configuration section bound to <typeparamref name="TOptions"/>.</param>
    /// <returns>The HTTP client builder for <typeparamref name="TClient"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="section"/> is null.</exception>
    /// <remarks>
    /// <para>
    /// This method is not compatible with Native AOT or trimming.
    /// Options binding uses <see cref="OptionsRegistrationExtensions.AddValidatedOptions{TOptions}"/>, which reflects over <typeparamref name="TOptions"/>.
    /// </para>
    /// <para>
    /// Use <see cref="AddRestClient(IServiceCollection, string, IConfiguration, JsonSerializerContext?)"/> or
    /// <see cref="AddRestClient{TClient, TImplementation}(IServiceCollection, IConfiguration, JsonSerializerContext?)"/>
    /// with a source-generated <see cref="JsonSerializerContext"/> instead.
    /// </para>
    /// </remarks>
    [RequiresUnreferencedCode("Binding and data-annotation validation reflect over TOptions. For Native AOT, bind a concrete options type in the application with the configuration binding generator.")]
    [RequiresDynamicCode("Binding configuration to an arbitrary options type may require runtime code generation.")]
    [Obsolete("AddResilientJsonClient binds options with reflection and is not compatible with Native AOT or trimming. Use AddRestClient with a source-generated JsonSerializerContext, and register extra options with AddBoundOptions. To keep injecting HttpClient, use AddWorkerHttpClient(name, section).AddTypedClient<T>().")]
    public static IHttpClientBuilder AddResilientJsonClient<
        TClient,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TImplementation,
        [DynamicallyAccessedMembers(
            DynamicallyAccessedMemberTypes.PublicParameterlessConstructor
            | DynamicallyAccessedMemberTypes.PublicProperties
            | DynamicallyAccessedMemberTypes.NonPublicProperties)]
        TOptions>(
        this IServiceCollection services,
        IConfiguration section)
        where TClient : class
        where TImplementation : class, TClient
        where TOptions : HttpClientEndpointOptions, new()
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(section);

        services.AddValidatedOptions<TOptions>(section);
        services.AddSingleton<IValidateOptions<TOptions>>(
            new HttpClientEndpointOptionsValidator<TOptions>(requireBaseAddress: true));

        var builder = services.AddHttpClient<TClient, TImplementation>((serviceProvider, client) =>
        {
            var options = serviceProvider.GetRequiredService<IOptions<TOptions>>().Value;
            ConfigureClientBase(client, options, requireBaseAddress: true);
        });

        builder.ConfigurePrimaryHttpMessageHandler(serviceProvider =>
        {
            var options = serviceProvider.GetRequiredService<IOptions<TOptions>>().Value;
            var logger = serviceProvider.GetService<ILoggerFactory>()?.CreateLogger("WorkerKit.Hosting.Http.Tls");
            return HttpClientTlsHelper.CreatePrimaryHandler(options, logger, typeof(TClient).Name);
        });

        // Registered first, so it is the outermost handler and sees the response body after the resilience handler returns.
        builder.AddHttpMessageHandler(serviceProvider =>
        {
            var monitor = serviceProvider.GetRequiredService<IOptionsMonitor<TOptions>>();
            var timeProvider = serviceProvider.GetService<TimeProvider>() ?? TimeProvider.System;
            return new HttpResponseDeadlineHandler(
                () =>
                {
                    var resilience = monitor.CurrentValue.Resilience;
                    return new HttpResponseDeadlineHandler.DeadlineSettings(
                        TimeSpan.FromSeconds(resilience.TotalRequestTimeoutSeconds),
                        resilience.Enabled);
                },
                timeProvider,
                pollyTimeoutWhenEnabled: true);
        });

        builder.AddHttpMessageHandler(serviceProvider =>
        {
            var monitor = serviceProvider.GetRequiredService<IOptionsMonitor<TOptions>>();
            return new HttpClientAuthHandler(() => monitor.CurrentValue);
        });

        builder.AddStandardResilienceHandler().Configure((resilience, serviceProvider) =>
        {
            var options = serviceProvider.GetRequiredService<IOptions<TOptions>>().Value;
            ResilienceConfigurator.Apply(resilience, options.Resilience);
        });

        // Registered after the resilience handler, which sets HttpClient.Timeout to infinite.
        builder.ConfigureHttpClient((serviceProvider, client) =>
        {
            var options = serviceProvider.GetRequiredService<IOptions<TOptions>>().Value;
            if (!options.Resilience.Enabled)
            {
                client.Timeout = TimeSpan.FromSeconds(options.Resilience.TotalRequestTimeoutSeconds);
            }
        });

        return builder;
    }

    /// <summary>
    /// Registers a typed client for a large download.
    /// The client does not use the standard resilience handler, because that handler buffers the body so a retry can send it again.
    /// <see cref="HttpClient.Timeout"/> is infinite. The caller cancels with the request token.
    /// Connect timeout is <see cref="HttpResilienceOptions.AttemptTimeoutSeconds"/> from <typeparamref name="TOptions"/>.
    /// Call <see cref="SendStreamingAsync"/> or <see cref="HttpClient.GetStreamAsync(string, CancellationToken)"/> so the body is not buffered.
    /// When <see cref="HttpClientEndpointOptions.BaseAddress"/> is null, empty, or white space, <see cref="HttpClient.BaseAddress"/> stays unset
    /// and the caller passes an absolute URL. <see cref="HttpClientEndpointOptions.AutomaticDecompression"/> defaults to true.
    /// </summary>
    /// <typeparam name="TClient">Client type resolved by callers.</typeparam>
    /// <typeparam name="TImplementation">Implementation registered for <typeparamref name="TClient"/>.</typeparam>
    /// <typeparam name="TOptions">Endpoint options bound from <paramref name="section"/>.</typeparam>
    /// <param name="services">Service collection to update.</param>
    /// <param name="section">Configuration section bound to <typeparamref name="TOptions"/>.</param>
    /// <returns>The HTTP client builder for <typeparamref name="TClient"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="section"/> is null.</exception>
    /// <remarks>
    /// Options binding uses <see cref="OptionsRegistrationExtensions.AddValidatedOptions{TOptions}"/>, which reflects over <typeparamref name="TOptions"/>.
    /// </remarks>
    [RequiresUnreferencedCode("Binding and data-annotation validation reflect over TOptions. For Native AOT, bind a concrete options type in the application with the configuration binding generator.")]
    [RequiresDynamicCode("Binding configuration to an arbitrary options type may require runtime code generation.")]
    [Obsolete("The generic AddStreamingClient binds options with reflection and is not compatible with Native AOT or trimming. Use AddStreamingClient(name, section) with AddTypedClient, or AddStreamingClient<TClient, TImplementation>(section).")]
    public static IHttpClientBuilder AddStreamingClient<
        TClient,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TImplementation,
        [DynamicallyAccessedMembers(
            DynamicallyAccessedMemberTypes.PublicParameterlessConstructor
            | DynamicallyAccessedMemberTypes.PublicProperties
            | DynamicallyAccessedMemberTypes.NonPublicProperties)]
        TOptions>(
        this IServiceCollection services,
        IConfiguration section)
        where TClient : class
        where TImplementation : class, TClient
        where TOptions : HttpClientEndpointOptions, new()
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(section);

        services.AddValidatedOptions<TOptions>(section);
        services.AddSingleton<IValidateOptions<TOptions>>(
            new HttpClientEndpointOptionsValidator<TOptions>(requireBaseAddress: false));

        var builder = services.AddHttpClient<TClient, TImplementation>((serviceProvider, client) =>
        {
            var options = serviceProvider.GetRequiredService<IOptions<TOptions>>().Value;
            ConfigureClientBase(client, options, requireBaseAddress: false);
        });

        builder.ConfigurePrimaryHttpMessageHandler(serviceProvider =>
        {
            var options = serviceProvider.GetRequiredService<IOptions<TOptions>>().Value;
            var logger = serviceProvider.GetService<ILoggerFactory>()?.CreateLogger("WorkerKit.Hosting.Http.Tls");
            return HttpClientTlsHelper.CreatePrimaryHandler(options, logger, typeof(TClient).Name);
        });

        builder.AddHttpMessageHandler(serviceProvider =>
        {
            var monitor = serviceProvider.GetRequiredService<IOptionsMonitor<TOptions>>();
            return new HttpClientAuthHandler(() => monitor.CurrentValue);
        });

        return builder;
    }

    /// <summary>
    /// Registers an AOT-compatible named <see cref="HttpClient"/> for a large download.
    /// The client does not use the standard resilience handler, because that handler buffers the body so a retry can send it again.
    /// <see cref="HttpClient.Timeout"/> is infinite. The caller cancels with the request token.
    /// Connect timeout is <see cref="HttpResilienceOptions.AttemptTimeoutSeconds"/> from <paramref name="section"/>.
    /// Call <see cref="SendStreamingAsync"/> or <see cref="HttpClient.GetStreamAsync(string, CancellationToken)"/> so the body is not buffered.
    /// When <see cref="HttpClientEndpointOptions.BaseAddress"/> is null, empty, or white space, <see cref="HttpClient.BaseAddress"/> stays unset
    /// and the caller passes an absolute URL. <see cref="HttpClientEndpointOptions.AutomaticDecompression"/> defaults to true.
    /// Resolve the client with <c>IHttpClientFactory.CreateClient(name)</c>, or add a typed client with <c>AddTypedClient</c>.
    /// </summary>
    /// <param name="services">Service collection to update.</param>
    /// <param name="name">Logical client name.</param>
    /// <param name="section">Configuration section bound to <see cref="HttpClientEndpointOptions"/> without reflection.</param>
    /// <returns>The HTTP client builder for <paramref name="name"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="section"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is null, empty, or whitespace.</exception>
    /// <remarks>
    /// Options are bound to named <see cref="HttpClientEndpointOptions"/> for <paramref name="name"/>, so they are separate from the options of REST clients.
    /// Extra properties of a derived options type are not bound; register them with <see cref="OptionsRegistrationExtensions.AddBoundOptions{TOptions}(IServiceCollection, IConfiguration, Action{TOptions, IConfiguration})"/>.
    /// </remarks>
    public static IHttpClientBuilder AddStreamingClient(
        this IServiceCollection services,
        string name,
        IConfiguration section) =>
        AddStreamingClient(services, name, section, configureDefaults: null, configure: null);

    /// <summary>
    /// Registers an AOT-compatible named <see cref="HttpClient"/> for a large download, with callbacks that adjust the bound options.
    /// The client does not use the standard resilience handler, <see cref="HttpClient.Timeout"/> is infinite, and <see cref="HttpClientEndpointOptions.BaseAddress"/> is optional.
    /// </summary>
    /// <param name="services">Service collection to update.</param>
    /// <param name="name">Logical client name.</param>
    /// <param name="section">Configuration section bound to <see cref="HttpClientEndpointOptions"/> without reflection.</param>
    /// <param name="configureDefaults">Optional callback applied before <paramref name="section"/> is bound, so configured values override it. It runs again on every configuration reload.</param>
    /// <param name="configure">Optional callback applied after <paramref name="section"/> is bound and before validation.</param>
    /// <returns>The HTTP client builder for <paramref name="name"/>. Resolve the client with <c>IHttpClientFactory.CreateClient(name)</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="section"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is null, empty, or whitespace.</exception>
    public static IHttpClientBuilder AddStreamingClient(
        this IServiceCollection services,
        string name,
        IConfiguration section,
        Action<HttpClientEndpointOptions>? configureDefaults,
        Action<HttpClientEndpointOptions>? configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(section);

        if (section is IConfigurationSection { Path: { Length: > 0 } path })
        {
            services.RememberSection(path);
        }

        var optionsBuilder = services.AddOptions<StreamingClientEndpointOptions>(name);
        if (configureDefaults is not null)
        {
            optionsBuilder.Configure(configureDefaults);
        }

        optionsBuilder
            .Configure(options => HttpClientEndpointOptionsBinder.Bind(section, options))
            .ValidateOnStart();
        if (configure is not null)
        {
            optionsBuilder.PostConfigure(configure);
        }

        services.AddSingleton<IOptionsChangeTokenSource<StreamingClientEndpointOptions>>(
            new ConfigurationChangeTokenSource<StreamingClientEndpointOptions>(name, section));
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidateOptions<StreamingClientEndpointOptions>>(
                new StreamingEndpointOptionsValidator()));

        var builder = services.AddHttpClient(name, (serviceProvider, client) =>
        {
            var options = serviceProvider.GetRequiredService<IOptionsMonitor<StreamingClientEndpointOptions>>().Get(name);
            ConfigureClientBase(client, options, requireBaseAddress: false);
        });

        builder.ConfigurePrimaryHttpMessageHandler(serviceProvider =>
        {
            var options = serviceProvider.GetRequiredService<IOptionsMonitor<StreamingClientEndpointOptions>>().Get(name);
            var logger = serviceProvider.GetService<ILoggerFactory>()?.CreateLogger("WorkerKit.Hosting.Http.Tls");
            return HttpClientTlsHelper.CreatePrimaryHandler(options, logger, name);
        });

        builder.AddHttpMessageHandler(serviceProvider =>
        {
            var monitor = serviceProvider.GetRequiredService<IOptionsMonitor<StreamingClientEndpointOptions>>();
            return new HttpClientAuthHandler(() => monitor.Get(name));
        });

        return builder;
    }

    /// <summary>
    /// Registers an AOT-compatible typed client <typeparamref name="TClient"/> backed by <typeparamref name="TImplementation"/> for a large download.
    /// <typeparamref name="TImplementation"/> injects <see cref="HttpClient"/>. The client name is <c>typeof(TClient).Name</c>.
    /// The client does not use the standard resilience handler, <see cref="HttpClient.Timeout"/> is infinite, and <see cref="HttpClientEndpointOptions.BaseAddress"/> is optional.
    /// Options are bound from <paramref name="section"/> without reflection.
    /// </summary>
    /// <typeparam name="TClient">Client interface or type resolved by callers.</typeparam>
    /// <typeparam name="TImplementation">Implementation registered for <typeparamref name="TClient"/>. Its constructor receives the named <see cref="HttpClient"/>.</typeparam>
    /// <param name="services">Service collection to update.</param>
    /// <param name="section">Configuration section bound to <see cref="HttpClientEndpointOptions"/> without reflection.</param>
    /// <returns>The HTTP client builder for <typeparamref name="TClient"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="section"/> is null.</exception>
    public static IHttpClientBuilder AddStreamingClient<
        TClient,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TImplementation>(
        this IServiceCollection services,
        IConfiguration section)
        where TClient : class
        where TImplementation : class, TClient =>
        AddStreamingClient<TClient, TImplementation>(services, section, configureDefaults: null, configure: null);

    /// <summary>
    /// Registers an AOT-compatible typed client <typeparamref name="TClient"/> backed by <typeparamref name="TImplementation"/> for a large download,
    /// with callbacks that adjust the bound options.
    /// <typeparamref name="TImplementation"/> injects <see cref="HttpClient"/>. The client name is <c>typeof(TClient).Name</c>.
    /// </summary>
    /// <typeparam name="TClient">Client interface or type resolved by callers.</typeparam>
    /// <typeparam name="TImplementation">Implementation registered for <typeparamref name="TClient"/>. Its constructor receives the named <see cref="HttpClient"/>.</typeparam>
    /// <param name="services">Service collection to update.</param>
    /// <param name="section">Configuration section bound to <see cref="HttpClientEndpointOptions"/> without reflection.</param>
    /// <param name="configureDefaults">Optional callback applied before <paramref name="section"/> is bound, so configured values override it. It runs again on every configuration reload.</param>
    /// <param name="configure">Optional callback applied after <paramref name="section"/> is bound and before validation.</param>
    /// <returns>The HTTP client builder for <typeparamref name="TClient"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="section"/> is null.</exception>
    public static IHttpClientBuilder AddStreamingClient<
        TClient,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TImplementation>(
        this IServiceCollection services,
        IConfiguration section,
        Action<HttpClientEndpointOptions>? configureDefaults,
        Action<HttpClientEndpointOptions>? configure)
        where TClient : class
        where TImplementation : class, TClient
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(section);

        var builder = services.AddStreamingClient(typeof(TClient).Name, section, configureDefaults, configure);
        return builder.AddTypedClient<TClient, TImplementation>();
    }

    /// <summary>
    /// Sends <paramref name="request"/> and returns the response before the body is read.
    /// The completion option is <see cref="HttpCompletionOption.ResponseHeadersRead"/>, so a large download is not buffered.
    /// The caller disposes the response, which disposes the body stream.
    /// </summary>
    /// <param name="client">Client that sends <paramref name="request"/>.</param>
    /// <param name="request">Request to send. This method does not dispose it.</param>
    /// <param name="cancellationToken">Token passed to <see cref="HttpClient.SendAsync(HttpRequestMessage, HttpCompletionOption, CancellationToken)"/>.</param>
    /// <returns>The response. Its content stream still holds the unread body.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="client"/> or <paramref name="request"/> is null.</exception>
    public static Task<HttpResponseMessage> SendStreamingAsync(
        this HttpClient client,
        HttpRequestMessage request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(request);
        return client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }

    private static void ConfigureClientBase(HttpClient client, HttpClientEndpointOptions options, bool requireBaseAddress)
    {
        if (!string.IsNullOrWhiteSpace(options.BaseAddress))
        {
            var address = options.BaseAddress.Trim();
            if (!address.EndsWith('/'))
            {
                address += "/";
            }

            client.BaseAddress = new Uri(address, UriKind.Absolute);
        }
        else if (requireBaseAddress)
        {
            throw new InvalidOperationException("HttpClientEndpointOptions.BaseAddress is required.");
        }

        client.Timeout = Timeout.InfiniteTimeSpan;
        if (!string.IsNullOrWhiteSpace(options.UserAgent))
        {
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", options.UserAgent);
        }
    }
}
