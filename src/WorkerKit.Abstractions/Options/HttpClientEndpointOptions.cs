namespace WorkerKit.Abstractions.Options;

/// <summary>Base address, user agent, decompression, authentication, TLS, and resilience settings for an HTTP client.</summary>
public class HttpClientEndpointOptions
{
    /// <summary>Base address of the client.</summary>
    /// <remarks>
    /// The initializer is <c>""</c>. <c>AddResilientJsonClient</c> and <c>AddRestClient</c> require a non-empty absolute http or https URI.
    /// <c>AddStreamingClient</c> leaves <c>HttpClient.BaseAddress</c> unset when this value is null, empty, or white space,
    /// so the caller can pass an absolute URL.
    /// </remarks>
    public string BaseAddress { get; set; } = "";

    /// <summary>User-Agent value for the client.</summary>
    /// <remarks>The initializer is <c>WorkerKit/0.1</c>.</remarks>
    public string UserAgent { get; set; } = "WorkerKit/0.1";

    /// <summary>
    /// When true, the client decompresses response bodies automatically.
    /// When false, the caller receives the raw compressed bytes.
    /// </summary>
    /// <remarks>The initializer is <see langword="true"/>, which preserves automatic decompression.</remarks>
    public bool AutomaticDecompression { get; set; } = true;

    /// <summary>Authentication and default header settings for the client.</summary>
    /// <remarks>The initializer is a new <see cref="HttpClientAuthOptions"/>.</remarks>
    public HttpClientAuthOptions Auth { get; set; } = new();

    /// <summary>TLS trust, pinning, and client certificate settings for the client.</summary>
    /// <remarks>The initializer is a new <see cref="HttpClientTlsOptions"/>.</remarks>
    public HttpClientTlsOptions Tls { get; set; } = new();

    /// <summary>Resilience settings for the client.</summary>
    /// <remarks>The initializer is a new <see cref="HttpResilienceOptions"/>.</remarks>
    public HttpResilienceOptions Resilience { get; set; } = new();
}
