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
        JsonSerializerContext? jsonContext)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(section);

        if (section is IConfigurationSection { Path: { Length: > 0 } path })
        {
            services.RememberSection(path);
        }

        services.AddOptions<HttpClientEndpointOptions>(name)
            .Configure(options => HttpClientEndpointOptionsBinder.Bind(section, options))
            .ValidateOnStart();
        services.AddSingleton<IOptionsChangeTokenSource<HttpClientEndpointOptions>>(
            new ConfigurationChangeTokenSource<HttpClientEndpointOptions>(name, section));
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidateOptions<HttpClientEndpointOptions>>(
                new HttpClientEndpointOptionsValidator<HttpClientEndpointOptions>(requireBaseAddress: true)));

        var builder = services.AddHttpClient(name, (serviceProvider, client) =>
        {
            var options = serviceProvider.GetRequiredService<IOptionsMonitor<HttpClientEndpointOptions>>().Get(name);
            ConfigureClientBase(client, options, requireBaseAddress: true);
            if (client.DefaultRequestHeaders.Accept.Count == 0)
            {
                client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            }
        });

        builder.ConfigurePrimaryHttpMessageHandler(serviceProvider =>
        {
            var options = serviceProvider.GetRequiredService<IOptionsMonitor<HttpClientEndpointOptions>>().Get(name);
            var logger = serviceProvider.GetService<ILoggerFactory>()?.CreateLogger("WorkerKit.Hosting.Http.Tls");
            return HttpClientTlsHelper.CreatePrimaryHandler(options, logger, name);
        });

        builder.AddHttpMessageHandler(serviceProvider =>
        {
            var monitor = serviceProvider.GetRequiredService<IOptionsMonitor<HttpClientEndpointOptions>>();
            return new HttpClientAuthHandler(() => monitor.Get(name));
        });

        builder.AddStandardResilienceHandler().Configure((resilience, serviceProvider) =>
        {
            var options = serviceProvider.GetRequiredService<IOptionsMonitor<HttpClientEndpointOptions>>().Get(name);
            ResilienceConfigurator.Apply(resilience, options.Resilience);
        });

        services.TryAddSingleton<IWorkerRestClientFactory, WorkerRestClientFactory>();
        services.AddSingleton(new RestClientContextRegistration(name, jsonContext));
        services.AddKeyedTransient<WorkerRestClient>(name, (serviceProvider, _) =>
            serviceProvider.GetRequiredService<IWorkerRestClientFactory>().CreateClient(name));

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
    /// <see cref="HttpClient.Timeout"/> is infinite because the resilience handler owns the timeouts.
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
    /// For Native AOT without reflection, use <see cref="AddRestClient(IServiceCollection, string, IConfiguration, JsonSerializerContext?)"/>.
    /// </remarks>
    [RequiresUnreferencedCode("Binding and data-annotation validation reflect over TOptions. For Native AOT, bind a concrete options type in the application with the configuration binding generator.")]
    [RequiresDynamicCode("Binding configuration to an arbitrary options type may require runtime code generation.")]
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
