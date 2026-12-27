using System.Net;

namespace WorkerKit.Hosting.Http;

/// <summary>
/// Exception thrown by <see cref="WorkerRestClient"/> when an HTTP call returns a non-success status code
/// or an unreadable response body. Carries a truncated, redacted snippet of the response body.
/// </summary>
public sealed class RestClientException : HttpRequestException
{
    /// <summary>Creates a new <see cref="RestClientException"/>.</summary>
    /// <param name="message">Summary message describing the failure.</param>
    /// <param name="statusCode">HTTP status code returned by the remote endpoint.</param>
    /// <param name="requestUri">Sanitized request URI (query string and user info omitted).</param>
    /// <param name="responseBodySnippet">Truncated and redacted response body snippet, if available.</param>
    /// <param name="innerException">Optional inner exception.</param>
    public RestClientException(
        string message,
        HttpStatusCode statusCode,
        Uri? requestUri = null,
        string? responseBodySnippet = null,
        Exception? innerException = null)
        : base(message, innerException, statusCode)
    {
        RequestUri = requestUri;
        ResponseBodySnippet = responseBodySnippet;
    }

    /// <summary>Sanitized request URI with query string and user info removed.</summary>
    public Uri? RequestUri { get; }

    /// <summary>Truncated and redacted snippet of the error response body, when present.</summary>
    public string? ResponseBodySnippet { get; }
}
