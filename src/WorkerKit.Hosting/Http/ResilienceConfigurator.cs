using System.Threading.RateLimiting;
using Microsoft.Extensions.Http.Resilience;
using Polly;
using Polly.Retry;
using WorkerKit.Abstractions.Options;

namespace WorkerKit.Hosting.Http;

internal static class ResilienceConfigurator
{
    public static void Apply(HttpStandardResilienceOptions target, HttpResilienceOptions source)
    {
        if (!source.Enabled)
        {
            // Keep the handler in the pipeline but make every strategy a pass-through.
            target.Retry.ShouldHandle = static _ => PredicateResult.False();
            target.CircuitBreaker.ShouldHandle = static _ => PredicateResult.False();
            target.TotalRequestTimeout.TimeoutGenerator = static _ => new ValueTask<TimeSpan>(Timeout.InfiniteTimeSpan);
            target.AttemptTimeout.TimeoutGenerator = static _ => new ValueTask<TimeSpan>(Timeout.InfiniteTimeSpan);
            // The default limiter allows 1000 concurrent requests and no queue.
            target.RateLimiter.RateLimiter = static _ => new ValueTask<RateLimitLease>(UnlimitedLease.Instance);
            // Polly requires the sampling window to be at least twice the attempt timeout; the circuit breaker never opens here.
            target.AttemptTimeout.Timeout = TimeSpan.FromSeconds(1);
            target.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(2);
            target.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(2);
            return;
        }

        if (source.MaxRetryAttempts == 0)
        {
            // Polly requires at least one retry attempt, so disable retries through the predicate instead.
            target.Retry.MaxRetryAttempts = 1;
            target.Retry.ShouldHandle = static _ => PredicateResult.False();
        }
        else
        {
            target.Retry.MaxRetryAttempts = source.MaxRetryAttempts;
            if (!source.RetryUnsafeMethods)
            {
                var shouldHandle = target.Retry.ShouldHandle;
                target.Retry.ShouldHandle = async args =>
                    !IsUnsafe(GetMethod(args)) && await shouldHandle(args).ConfigureAwait(false);
            }
        }

        target.Retry.Delay = TimeSpan.FromSeconds(source.RetryDelaySeconds);
        target.Retry.BackoffType = DelayBackoffType.Exponential;
        target.Retry.UseJitter = true;
        var attemptTimeoutSeconds = source.AttemptTimeoutSeconds;
        if (source.MaxRetryAttempts == 0 && attemptTimeoutSeconds > source.TotalRequestTimeoutSeconds)
        {
            // Polly rejects an attempt timeout longer than the total timeout. With retries disabled, the total is the only limit.
            attemptTimeoutSeconds = source.TotalRequestTimeoutSeconds;
        }

        target.AttemptTimeout.Timeout = TimeSpan.FromSeconds(attemptTimeoutSeconds);
        target.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(source.TotalRequestTimeoutSeconds);
        target.CircuitBreaker.FailureRatio = source.CircuitBreakerFailureRatio;
        target.CircuitBreaker.MinimumThroughput = source.CircuitBreakerMinimumThroughput;
        target.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(source.CircuitBreakerSamplingSeconds);
        target.CircuitBreaker.BreakDuration = TimeSpan.FromSeconds(source.CircuitBreakerBreakDurationSeconds);
    }

    private sealed class UnlimitedLease : RateLimitLease
    {
        public static UnlimitedLease Instance { get; } = new();

        public override bool IsAcquired => true;

        public override IEnumerable<string> MetadataNames => Array.Empty<string>();

        public override bool TryGetMetadata(string metadataName, out object? metadata)
        {
            metadata = default;
            return false;
        }
    }

    private static HttpMethod? GetMethod(RetryPredicateArguments<HttpResponseMessage> args) =>
        args.Outcome.Result?.RequestMessage?.Method ?? args.Context.GetRequestMessage()?.Method;

    private static bool IsUnsafe(HttpMethod? method) =>
        method is not null
        && (method == HttpMethod.Post
            || method == HttpMethod.Put
            || method == HttpMethod.Patch
            || method == HttpMethod.Delete
            || method == HttpMethod.Connect);
}
