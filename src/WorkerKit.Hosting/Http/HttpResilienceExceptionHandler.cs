using Polly.CircuitBreaker;
using Polly.RateLimiting;
using Polly.Timeout;

namespace WorkerKit.Hosting.Http;

/// <summary>
/// Sits outside the standard resilience handler and translates Polly exceptions into the exceptions
/// that <see cref="HttpClient"/> callers expect.
/// </summary>
internal sealed class HttpResilienceExceptionHandler : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutRejectedException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TaskCanceledException(
                "The HTTP request timed out.",
                new TimeoutException("The HTTP request timed out.", exception),
                cancellationToken);
        }
        catch (BrokenCircuitException exception)
        {
            throw new HttpRequestException("The circuit breaker is open and blocked the HTTP request.", exception);
        }
        catch (RateLimiterRejectedException exception)
        {
            throw new HttpRequestException("The rate limiter rejected the HTTP request.", exception);
        }
    }
}
