using System.Net.Http.Headers;
using System.Text;
using WorkerKit.Abstractions.Options;

namespace WorkerKit.Hosting.Http;

internal sealed class HttpClientAuthHandler : DelegatingHandler
{
    private readonly Func<HttpClientEndpointOptions> _optionsAccessor;

    public HttpClientAuthHandler(Func<HttpClientEndpointOptions> optionsAccessor)
    {
        ArgumentNullException.ThrowIfNull(optionsAccessor);
        _optionsAccessor = optionsAccessor;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var auth = _optionsAccessor().Auth;
        if (auth is not null)
        {
            ApplyAuth(request, auth);
            ApplyDefaultHeaders(request, auth.DefaultHeaders);
        }

        return base.SendAsync(request, cancellationToken);
    }

    private static void ApplyAuth(HttpRequestMessage request, HttpClientAuthOptions auth)
    {
        switch (auth.Scheme)
        {
            case HttpClientAuthScheme.Bearer:
                if (request.Headers.Authorization is null && !string.IsNullOrWhiteSpace(auth.Token))
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", auth.Token.Trim());
                }

                break;

            case HttpClientAuthScheme.Basic:
                if (request.Headers.Authorization is null
                    && !string.IsNullOrWhiteSpace(auth.Username)
                    && auth.Password is not null)
                {
                    var credential = Convert.ToBase64String(
                        Encoding.UTF8.GetBytes($"{auth.Username}:{auth.Password}"));
                    request.Headers.Authorization = new AuthenticationHeaderValue("Basic", credential);
                }

                break;

            case HttpClientAuthScheme.ApiKey:
                if (!string.IsNullOrWhiteSpace(auth.HeaderName)
                    && !string.IsNullOrWhiteSpace(auth.ApiKey)
                    && !request.Headers.Contains(auth.HeaderName))
                {
                    request.Headers.TryAddWithoutValidation(auth.HeaderName.Trim(), auth.ApiKey);
                }

                break;
        }
    }

    private static void ApplyDefaultHeaders(HttpRequestMessage request, Dictionary<string, string>? defaultHeaders)
    {
        if (defaultHeaders is null || defaultHeaders.Count == 0)
        {
            return;
        }

        foreach (var (name, value) in defaultHeaders)
        {
            if (string.IsNullOrWhiteSpace(name) || request.Headers.Contains(name))
            {
                continue;
            }

            request.Headers.TryAddWithoutValidation(name.Trim(), value);
        }
    }
}
