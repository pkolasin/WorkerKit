namespace WorkerKit.Hosting.Workers;

/// <summary>
/// Supervision restart policy for <see cref="ContinuousWorker"/> with exponential backoff, jitter, stability reset, and permanent failure classification.
/// </summary>
public sealed class WorkerRestartPolicy
{
    /// <summary>Default restart policy: 1 s initial delay, 1 min max delay, 2x backoff, 20% jitter, 5 min reset window, unlimited restarts.</summary>
    public static WorkerRestartPolicy Default { get; } = new();

    /// <summary>Policy that never restarts a faulted worker (<see cref="MaxRestarts"/> = 0).</summary>
    public static WorkerRestartPolicy Never { get; } = new() { MaxRestarts = 0 };

    /// <summary>Delay before the first restart attempt. Default is 1 second.</summary>
    public TimeSpan InitialDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Maximum delay between restart attempts. Default is 1 minute.</summary>
    public TimeSpan MaxDelay { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>Exponential multiplier applied to each consecutive restart attempt. Default is 2.0.</summary>
    public double BackoffMultiplier { get; set; } = 2.0;

    /// <summary>Relative jitter fraction in [0, 1] applied around the computed delay. Default is 0.2.</summary>
    public double JitterRatio { get; set; } = 0.2;

    /// <summary>Duration of uninterrupted execution after which the consecutive restart counter resets to zero. Default is 5 minutes.</summary>
    public TimeSpan ResetAfter { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Maximum consecutive restarts before the worker stops restarting, or <see langword="null"/> for unlimited restarts.</summary>
    public int? MaxRestarts { get; set; }

    /// <summary>Behavior when <see cref="MaxRestarts"/> is exhausted or a permanent error occurs. Default is <see cref="WorkerRestartExhaustedBehavior.KeepFaulted"/>.</summary>
    public WorkerRestartExhaustedBehavior OnExhausted { get; set; } = WorkerRestartExhaustedBehavior.KeepFaulted;

    /// <summary>Optional predicate identifying exceptions that should be treated as permanent (non-restartable) failures.</summary>
    public Func<Exception, bool>? IsPermanent { get; set; }

    /// <summary>Computes the restart delay for 1-based <paramref name="attempt"/>.</summary>
    /// <param name="attempt">1-based consecutive restart attempt number.</param>
    /// <param name="jitterSample">Optional deterministic sample in [0, 1] used instead of <see cref="Random.Shared"/>.</param>
    /// <returns>Computed delay clamped to <c>[TimeSpan.Zero, MaxDelay]</c>.</returns>
    public TimeSpan ComputeDelay(int attempt, double? jitterSample = null)
    {
        if (attempt < 1)
        {
            attempt = 1;
        }

        if (InitialDelay <= TimeSpan.Zero || MaxDelay <= TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        var multiplier = BackoffMultiplier < 1.0 || double.IsNaN(BackoffMultiplier) || double.IsInfinity(BackoffMultiplier)
            ? 1.0
            : BackoffMultiplier;
        var maxMs = MaxDelay.TotalMilliseconds;
        var scaledMs = InitialDelay.TotalMilliseconds * Math.Pow(multiplier, attempt - 1);
        if (double.IsNaN(scaledMs) || double.IsInfinity(scaledMs) || scaledMs > maxMs)
        {
            scaledMs = maxMs;
        }

        var jitter = Math.Clamp(double.IsNaN(JitterRatio) ? 0.0 : JitterRatio, 0.0, 1.0);
        if (jitter > 0.0 && scaledMs > 0.0)
        {
            var sample = jitterSample.HasValue
                ? Math.Clamp(jitterSample.Value, 0.0, 1.0)
                : Random.Shared.NextDouble();
            var factor = (1.0 - jitter) + (2.0 * jitter * sample);
            scaledMs *= factor;
        }

        scaledMs = Math.Clamp(scaledMs, 0.0, maxMs);
        return TimeSpan.FromMilliseconds(scaledMs);
    }

    internal WorkerRestartPolicy Clone() => new()
    {
        InitialDelay = InitialDelay,
        MaxDelay = MaxDelay,
        BackoffMultiplier = BackoffMultiplier,
        JitterRatio = JitterRatio,
        ResetAfter = ResetAfter,
        MaxRestarts = MaxRestarts,
        OnExhausted = OnExhausted,
        IsPermanent = IsPermanent,
    };
}
