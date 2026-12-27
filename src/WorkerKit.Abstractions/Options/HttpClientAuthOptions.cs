namespace WorkerKit.Abstractions.Options;

/// <summary>Authentication and default request header settings for an HTTP client.</summary>
public sealed class HttpClientAuthOptions
{
    /// <summary>Authentication scheme applied to outgoing requests.</summary>
    /// <remarks>The initializer is <see cref="HttpClientAuthScheme.None"/>.</remarks>
    public HttpClientAuthScheme Scheme { get; set; } = HttpClientAuthScheme.None;

    /// <summary>Bearer token used when <see cref="Scheme"/> is <see cref="HttpClientAuthScheme.Bearer"/>.</summary>
    public string? Token { get; set; }

    /// <summary>Username used when <see cref="Scheme"/> is <see cref="HttpClientAuthScheme.Basic"/>.</summary>
    public string? Username { get; set; }

    /// <summary>Password used when <see cref="Scheme"/> is <see cref="HttpClientAuthScheme.Basic"/>.</summary>
    public string? Password { get; set; }

    /// <summary>Header name used when <see cref="Scheme"/> is <see cref="HttpClientAuthScheme.ApiKey"/>.</summary>
    public string? HeaderName { get; set; }

    /// <summary>API key value used when <see cref="Scheme"/> is <see cref="HttpClientAuthScheme.ApiKey"/>.</summary>
    public string? ApiKey { get; set; }

    /// <summary>Optional static non-secret headers added to outgoing requests when not already present.</summary>
    public Dictionary<string, string> DefaultHeaders { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}
