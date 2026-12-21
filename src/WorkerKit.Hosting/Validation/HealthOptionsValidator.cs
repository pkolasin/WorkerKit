using WorkerKit.Abstractions.Options;

namespace WorkerKit.Hosting.Validation;

/// <summary>Checks <see cref="HealthOptions.ListenUrl"/> and <see cref="HealthOptions.HeartbeatGracePadding"/>.</summary>
public sealed class HealthOptionsValidator : IValidateOptions<HealthOptions>
{
    /// <summary>
    /// An empty listen URL succeeds. A URL must be an absolute <c>http://</c> prefix that ends with <c>/</c> and uses a loopback host.
    /// When a URL is set, <see cref="HealthOptions.HeartbeatGracePadding"/> must be zero or positive.
    /// Range annotations on the publisher, file-stale, and heartbeat multipliers are checked with the same messages as data-annotation validation.
    /// </summary>
    /// <param name="name">Named-options name. This validator does not use it.</param>
    /// <param name="options">Options to check.</param>
    /// <returns>Success, or a failure that names the health setting that failed.</returns>
    public ValidateOptionsResult Validate(string? name, HealthOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();
        DataAnnotationFailures.Range(
            failures,
            nameof(HealthOptions),
            nameof(HealthOptions.PublisherPeriodSeconds),
            options.PublisherPeriodSeconds,
            1,
            86_400,
            "Health:PublisherPeriodSeconds must be between 1 and 86400.");
        DataAnnotationFailures.Range(
            failures,
            nameof(HealthOptions),
            nameof(HealthOptions.FileStaleMultiplier),
            options.FileStaleMultiplier,
            2,
            100,
            "Health:FileStaleMultiplier must be between 2 and 100.");
        DataAnnotationFailures.Range(
            failures,
            nameof(HealthOptions),
            nameof(HealthOptions.HeartbeatStaleMultiplier),
            options.HeartbeatStaleMultiplier,
            1,
            100,
            "Health:HeartbeatStaleMultiplier must be between 1 and 100.");

        if (string.IsNullOrWhiteSpace(options.ListenUrl))
        {
            return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
        }

        var url = options.ListenUrl.Trim();
        if (!url.EndsWith('/'))
        {
            failures.Add("Health:ListenUrl must end with '/' (HttpListener prefix).");
            return ValidateOptionsResult.Fail(failures);
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttp)
        {
            failures.Add("Health:ListenUrl must be an absolute http:// prefix. HTTPS is not enabled on the sample listener.");
            return ValidateOptionsResult.Fail(failures);
        }

        if (!uri.IsLoopback)
        {
            failures.Add("Health:ListenUrl must listen on 127.0.0.1, localhost, or ::1.");
            return ValidateOptionsResult.Fail(failures);
        }

        if (options.HeartbeatGracePadding < TimeSpan.Zero)
        {
            failures.Add("Health:HeartbeatGracePadding must be zero or positive.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
