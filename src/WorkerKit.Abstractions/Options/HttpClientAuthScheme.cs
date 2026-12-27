namespace WorkerKit.Abstractions.Options;

/// <summary>Authentication scheme applied to outgoing HTTP requests.</summary>
public enum HttpClientAuthScheme
{
    /// <summary>No authentication header is added.</summary>
    None = 0,

    /// <summary>Adds an <c>Authorization: Bearer &lt;token&gt;</c> header.</summary>
    Bearer = 1,

    /// <summary>Adds an <c>Authorization: Basic &lt;base64&gt;</c> header.</summary>
    Basic = 2,

    /// <summary>Adds a custom header carrying an API key.</summary>
    ApiKey = 3,
}
