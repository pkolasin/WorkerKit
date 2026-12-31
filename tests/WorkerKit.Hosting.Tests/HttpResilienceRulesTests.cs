
using WorkerKit.Abstractions.Options;
namespace WorkerKit.Hosting.Tests;

public sealed class HttpResilienceRulesTests
{
    [Fact]
    public void Defaults_are_valid()
    {
        var failures = HttpResilienceRules.Evaluate(new HttpResilienceOptions(), "OpenMeteo:Resilience");

        Assert.Empty(failures);
    }

    [Fact]
    public void Sampling_window_must_cover_two_attempts()
    {
        var options = new HttpResilienceOptions
        {
            AttemptTimeoutSeconds = 20,
            TotalRequestTimeoutSeconds = 60,
            CircuitBreakerSamplingSeconds = 30,
        };

        var failures = HttpResilienceRules.Evaluate(options, "OpenMeteo:Resilience");

        Assert.Contains(failures, failure => failure.Contains("CircuitBreakerSamplingSeconds", StringComparison.Ordinal));
    }
}

public sealed class HttpShortTotalTimeoutTests
{
    [Fact]
    public void Total_may_equal_or_be_less_than_attempt_when_retries_are_disabled()
    {
        var equal = new HttpResilienceOptions
        {
            MaxRetryAttempts = 0,
            AttemptTimeoutSeconds = 1,
            TotalRequestTimeoutSeconds = 1,
        };
        var shorter = new HttpResilienceOptions
        {
            MaxRetryAttempts = 0,
            AttemptTimeoutSeconds = 10,
            TotalRequestTimeoutSeconds = 1,
        };

        Assert.Empty(HttpResilienceRules.Evaluate(equal, "Api:Resilience"));
        Assert.Empty(HttpResilienceRules.Evaluate(shorter, "Api:Resilience"));
    }

    [Fact]
    public void Total_must_still_exceed_attempt_when_retries_are_enabled()
    {
        var options = new HttpResilienceOptions
        {
            MaxRetryAttempts = 1,
            AttemptTimeoutSeconds = 1,
            TotalRequestTimeoutSeconds = 1,
        };

        var failures = HttpResilienceRules.Evaluate(options, "Api:Resilience");

        Assert.Contains(failures, failure => failure.Contains("TotalRequestTimeoutSeconds must be greater than AttemptTimeoutSeconds", StringComparison.Ordinal));
    }

    [Fact]
    public void Sampling_rule_still_uses_the_configured_attempt_timeout_when_retries_are_disabled()
    {
        var options = new HttpResilienceOptions
        {
            MaxRetryAttempts = 0,
            AttemptTimeoutSeconds = 10,
            TotalRequestTimeoutSeconds = 1,
            CircuitBreakerSamplingSeconds = 10,
        };

        var failures = HttpResilienceRules.Evaluate(options, "Api:Resilience");

        Assert.Contains(failures, failure => failure.Contains("CircuitBreakerSamplingSeconds", StringComparison.Ordinal));
    }
}
