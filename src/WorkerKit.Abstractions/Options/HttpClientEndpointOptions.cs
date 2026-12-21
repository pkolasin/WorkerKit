namespace WorkerKit.Abstractions.Options;

/// <summary>Base address, user agent, decompression, and resilience settings for an HTTP client.</summary>
public class HttpClientEndpointOptions
{
    /// <summary>Base address of the client.</summary>
    /// <remarks>
    /// The initializer is <c>""</c>. <c>AddResilientJsonClient</c> requires a non-empty absolute http or https URI.
    /// <c>AddStreamingClient</c> leaves <c>HttpClient.BaseAddress</c> unset when this value is null, empty, or white space,
    /// so the caller can pass an absolute URL.
    /// </remarks>
    public string BaseAddress { get; set; } = "";

    /// <summary>User-Agent value for the client.</summary>
    /// <remarks>The initializer is <c>WorkerKit/0.1</c>.</remarks>
    public string UserAgent { get; set; } = "WorkerKit/0.1";

    /// <summary>
    /// When true, the streaming client decompresses response bodies automatically.
    /// When false, the caller receives the raw compressed bytes.
    /// </summary>
    /// <remarks>The initializer is <see langword="true"/>, which preserves automatic decompression.</remarks>
    public bool AutomaticDecompression { get; set; } = true;

    /// <summary>Resilience settings for the client.</summary>
    /// <remarks>The initializer is a new <see cref="HttpResilienceOptions"/>.</remarks>
    public HttpResilienceOptions Resilience { get; set; } = new();
}
