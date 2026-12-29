
using WorkerKit.Abstractions.Options;
namespace WorkerKit.Hosting.Validation;

/// <summary>
/// Checks lease, retry, and idle limits for <see cref="QueueWorkerOptions"/> against <paramref name="health"/>.
/// </summary>
/// <param name="health">Health options used to bound <see cref="QueueWorkerOptions.MaxIdleDelay"/>.</param>
public sealed class QueueWorkerOptionsValidator(IOptionsMonitor<HealthOptions> health) : IValidateOptions<QueueWorkerOptions>
{
    /// <summary>Minimum <see cref="QueueWorkerOptions.LeaseDuration"/> allowed when <see cref="QueueWorkerOptions.AutoRenewLease"/> is enabled.</summary>
    internal static readonly TimeSpan MinimumAutoRenewLeaseDuration = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Requires batch size, concurrency, and attempts in the annotated ranges,
    /// a positive lease of at most one day, a retry delay from zero through one hour,
    /// a positive minimum idle delay, and a maximum idle delay at least that large.
    /// When health options can be read, the maximum idle delay must not exceed the grace period for the minimum idle delay.
    /// </summary>
    /// <param name="name">Named-options name. An empty name uses <see cref="QueueWorkerOptions.SectionName"/> in failure text.</param>
    /// <param name="options">Options to check.</param>
    /// <returns>Success, or the collected failures.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is null.</exception>
    /// <remarks>
    /// The grace check calls <see cref="HealthOptions.HeartbeatGraceFor"/>. It is skipped when reading
    /// <see cref="IOptionsMonitor{TOptions}.CurrentValue"/> throws <see cref="OptionsValidationException"/>.
    /// </remarks>
    public ValidateOptionsResult Validate(string? name, QueueWorkerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var prefix = string.IsNullOrEmpty(name) ? QueueWorkerOptions.SectionName : $"{QueueWorkerOptions.SectionName}:{name}";
        var errors = new List<string>();
        DataAnnotationFailures.Range(
            errors,
            nameof(QueueWorkerOptions),
            nameof(QueueWorkerOptions.BatchSize),
            options.BatchSize,
            1,
            10_000,
            "Queue BatchSize must be between 1 and 10000.");
        DataAnnotationFailures.Range(
            errors,
            nameof(QueueWorkerOptions),
            nameof(QueueWorkerOptions.MaxConcurrency),
            options.MaxConcurrency,
            1,
            100,
            "Queue MaxConcurrency must be between 1 and 100.");
        DataAnnotationFailures.Range(
            errors,
            nameof(QueueWorkerOptions),
            nameof(QueueWorkerOptions.MaxAttempts),
            options.MaxAttempts,
            1,
            100,
            "Queue MaxAttempts must be between 1 and 100.");
        if (options.LeaseDuration <= TimeSpan.Zero || options.LeaseDuration > TimeSpan.FromDays(1))
        {
            errors.Add($"{prefix}:LeaseDuration must be positive and at most 1 day.");
        }

        if (options.RetryDelay < TimeSpan.Zero || options.RetryDelay > TimeSpan.FromHours(1))
        {
            errors.Add($"{prefix}:RetryDelay must be zero or positive and at most 1 hour.");
        }

        if (options.MinIdleDelay <= TimeSpan.Zero)
        {
            errors.Add($"{prefix}:MinIdleDelay must be positive.");
        }
        else if (options.MaxIdleDelay < options.MinIdleDelay)
        {
            errors.Add($"{prefix}:MaxIdleDelay must be greater than or equal to MinIdleDelay.");
        }
        else if (TryGetHealth(out var healthOptions))
        {
            var grace = healthOptions.HeartbeatGraceFor(options.MinIdleDelay);
            if (options.MaxIdleDelay > grace)
            {
                errors.Add(
                    $"{prefix}:MaxIdleDelay ({options.MaxIdleDelay}) exceeds the heartbeat grace ({grace}) for MinIdleDelay. An idle queue would look stuck.");
            }
        }

        if (options.IdleTimeout is { } idleTimeout && idleTimeout <= TimeSpan.Zero)
        {
            errors.Add($"{prefix}:IdleTimeout must be positive when set.");
        }

        if (!Enum.IsDefined(options.IdleMode))
        {
            errors.Add($"{prefix}:IdleMode '{options.IdleMode}' is not a valid QueueIdleMode.");
        }

        if (options.MaxRenewalDuration <= TimeSpan.Zero)
        {
            errors.Add($"{prefix}:MaxRenewalDuration must be positive.");
        }

        if (options.AutoRenewLease)
        {
            if (options.LeaseDuration < MinimumAutoRenewLeaseDuration)
            {
                errors.Add(
                    $"{prefix}:LeaseDuration ({options.LeaseDuration}) must be at least {MinimumAutoRenewLeaseDuration} when AutoRenewLease is enabled.");
            }

            if (options.MaxRenewalDuration <= options.LeaseDuration)
            {
                errors.Add(
                    $"{prefix}:MaxRenewalDuration ({options.MaxRenewalDuration}) must be greater than LeaseDuration ({options.LeaseDuration}) when AutoRenewLease is enabled.");
            }
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }

    private bool TryGetHealth(out HealthOptions options)
    {
        try
        {
            options = health.CurrentValue;
            return true;
        }
        catch (OptionsValidationException)
        {
            // Health options report their own startup error.
            options = null!;
            return false;
        }
    }
}
