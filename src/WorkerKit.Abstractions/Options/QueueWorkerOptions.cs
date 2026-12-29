using System.ComponentModel.DataAnnotations;

namespace WorkerKit.Abstractions.Options;

/// <summary>
/// Settings for one <c>QueueWorker&lt;T&gt;</c> or <c>BatchQueueWorker&lt;T&gt;</c>. Bind a named instance per worker: <c>Queue:{worker name}</c>.
/// </summary>
public sealed class QueueWorkerOptions
{
    /// <summary>Configuration section name. The value is <c>Queue</c>.</summary>
    public const string SectionName = "Queue";

    /// <summary>
    /// When false the hosted worker returns without registering a heartbeat.
    /// The example queue worker defaults to false.
    /// </summary>
    /// <remarks>The property has no initializer, so the value is <see langword="false"/>.</remarks>
    public bool Enabled { get; set; }

    /// <summary>Number of items claimed in one batch.</summary>
    /// <remarks>The initializer is <c>10</c>. <see cref="RangeAttribute"/> allows 1 through 10000.</remarks>
    [Range(1, 10_000, ErrorMessage = "Queue BatchSize must be between 1 and 10000.")]
    public int BatchSize { get; set; } = 10;

    /// <summary>Maximum number of items handled at the same time.</summary>
    /// <remarks>The initializer is <c>1</c>. <see cref="RangeAttribute"/> allows 1 through 100.</remarks>
    [Range(1, 100, ErrorMessage = "Queue MaxConcurrency must be between 1 and 100.")]
    public int MaxConcurrency { get; set; } = 1;

    /// <summary>How long a claim owns an item. After this, another worker may claim it.</summary>
    /// <remarks>The initializer is <c>TimeSpan.FromMinutes(1)</c>.</remarks>
    public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>Maximum number of attempts for one item.</summary>
    /// <remarks>The initializer is <c>5</c>. <see cref="RangeAttribute"/> allows 1 through 100.</remarks>
    [Range(1, 100, ErrorMessage = "Queue MaxAttempts must be between 1 and 100.")]
    public int MaxAttempts { get; set; } = 5;

    /// <summary>Base delay before a released item can be claimed again. The worker multiplies it by the attempt.</summary>
    /// <remarks>The initializer is <c>TimeSpan.FromSeconds(5)</c>.</remarks>
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Delay after an iteration that received work, and the start of the empty-queue backoff.</summary>
    /// <remarks>The initializer is <c>TimeSpan.FromSeconds(1)</c>.</remarks>
    public TimeSpan MinIdleDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Upper bound of the empty-queue backoff. Must stay inside the heartbeat grace period.</summary>
    /// <remarks>The initializer is <c>TimeSpan.FromSeconds(30)</c>.</remarks>
    public TimeSpan MaxIdleDelay { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Optional idle threshold after which <c>OnIdleAsync</c> is invoked when no items have arrived.
    /// <see langword="null"/> (default) disables idle notifications.
    /// </summary>
    public TimeSpan? IdleTimeout { get; set; }

    /// <summary>
    /// Controls whether <c>OnIdleAsync</c> repeats every <see cref="IdleTimeout"/> while idle or fires once per idle period.
    /// Default is <see cref="QueueIdleMode.Repeat"/>.
    /// </summary>
    public QueueIdleMode IdleMode { get; set; } = QueueIdleMode.Repeat;

    /// <summary>
    /// When <see langword="true"/>, <c>QueueWorker&lt;T&gt;</c> and <c>BatchQueueWorker&lt;T&gt;</c> (over <see cref="Queues.IWorkQueue{T}"/>)
    /// automatically renew leases every <see cref="LeaseDuration"/> / 3 up to <see cref="MaxRenewalDuration"/>.
    /// Default is <see langword="false"/>.
    /// </summary>
    /// <remarks>
    /// Handlers must not renew leases manually while automatic lease renewal is enabled.
    /// Automatic lease renewal reduces duplicate processing on long-running work but cannot eliminate it; handlers must remain idempotent.
    /// </remarks>
    public bool AutoRenewLease { get; set; }

    /// <summary>
    /// Maximum total duration from claim for which automatic lease renewal keeps extending leases before cancelling processing
    /// and treating the item or batch as a normal failure. Default is 1 hour.
    /// </summary>
    /// <remarks>
    /// Must be positive. When <see cref="AutoRenewLease"/> is <see langword="true"/>, must be strictly greater than <see cref="LeaseDuration"/>.
    /// </remarks>
    public TimeSpan MaxRenewalDuration { get; set; } = TimeSpan.FromHours(1);
}
