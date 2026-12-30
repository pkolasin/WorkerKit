namespace WorkerKit.Abstractions.Queues;

/// <summary>
/// At-least-once work queue. The skeleton does not reference a broker or a database queue.
/// A durable implementation belongs in its own project and is registered as this interface.
/// </summary>
/// <remarks>
/// <para><b>Claim</b> atomically takes up to <c>max</c> items and leases each one for <c>leaseDuration</c>.
/// Two callers never receive the same item while its lease is still in the future.</para>
/// <para><b>Complete</b> finishes an item. Call it only after the handler has stored its result.</para>
/// <para><b>Release</b> returns an item to the queue after a transient failure or a shutdown, optionally delaying the next claim.
/// The delay is best-effort on transports and brokers that do not natively support per-message retry delays.</para>
/// <para><b>Fail</b> quarantines an item that will not succeed. The in-memory queue keeps those items in a dead-letter list.</para>
/// <para>A lease that expires because the process died returns the item to the queue on a later claim. Delivery is at-least-once.</para>
/// <para>Order is not guaranteed. When order matters for one key, the implementation must not lease two items with that <see cref="WorkItem{T}.PartitionKey"/> at the same time.</para>
/// <para><see cref="WorkItem{T}.Headers"/> carries optional transport, correlation, and W3C trace metadata such as <c>traceparent</c>, <c>tracestate</c>, and CloudEvents attributes.</para>
/// </remarks>
/// <typeparam name="T">Payload type.</typeparam>
public interface IWorkQueue<T>
{
    /// <summary>
    /// Atomically takes up to <paramref name="max"/> items and leases each one for <paramref name="leaseDuration"/>.
    /// Two callers never receive the same item while its lease is still in the future.
    /// </summary>
    /// <param name="max">Maximum number of items to claim.</param>
    /// <param name="leaseDuration">How long each claim lasts.</param>
    /// <param name="cancellationToken">Token the caller can use to cancel the claim.</param>
    /// <returns>The items leased by this call.</returns>
    /// <remarks>A lease that expires because the process died returns the item to the queue on a later claim.</remarks>
    Task<IReadOnlyList<WorkItem<T>>> ClaimAsync(int max, TimeSpan leaseDuration, CancellationToken cancellationToken);

    /// <summary>Finishes <paramref name="item"/>. Call it only after the handler has stored its result.</summary>
    /// <param name="item">Item to complete.</param>
    /// <param name="cancellationToken">Token the caller can use to cancel completion.</param>
    /// <returns>A task that completes when <paramref name="item"/> is finished.</returns>
    Task CompleteAsync(WorkItem<T> item, CancellationToken cancellationToken);

    /// <summary>Returns <paramref name="item"/> to the queue for another attempt, keeping this attempt counted.</summary>
    /// <remarks>Use <see cref="ReturnUnprocessedAsync"/> when the item was claimed but not processed, for example on a graceful shutdown.</remarks>
    /// <param name="item">Item to return.</param>
    /// <param name="delay">Optional delay before the item can be claimed again.</param>
    /// <param name="cancellationToken">Token the caller can use to cancel the release.</param>
    /// <returns>A task that completes when <paramref name="item"/> is back on the queue.</returns>
    /// <remarks>
    /// The delay is best-effort on transports and brokers that do not natively support per-message retry delays.
    /// Those implementations may make the item available immediately.
    /// </remarks>
    Task ReleaseAsync(WorkItem<T> item, TimeSpan? delay, CancellationToken cancellationToken);

    /// <summary>Quarantines <paramref name="item"/> so a later claim will not return it.</summary>
    /// <param name="item">Item that will not succeed.</param>
    /// <param name="reason">Why the item is quarantined.</param>
    /// <param name="cancellationToken">Token the caller can use to cancel the failure.</param>
    /// <returns>A task that completes when <paramref name="item"/> is quarantined.</returns>
    /// <remarks>The in-memory queue keeps quarantined items in a dead-letter list.</remarks>
    Task FailAsync(WorkItem<T> item, string reason, CancellationToken cancellationToken);

    /// <summary>Finishes every item in <paramref name="items"/>.</summary>
    /// <param name="items">Items to complete.</param>
    /// <param name="cancellationToken">Token the caller can use to cancel completion.</param>
    /// <returns>A task that completes when all items have been finished.</returns>
    /// <remarks>The default implementation calls <see cref="CompleteAsync"/> for each item in order.</remarks>
    async Task CompleteBatchAsync(IReadOnlyList<WorkItem<T>> items, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        for (var i = 0; i < items.Count; i++)
        {
            await CompleteAsync(items[i], cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Returns every item in <paramref name="items"/> to the queue, optionally delaying the next claim.</summary>
    /// <param name="items">Items to release.</param>
    /// <param name="delay">Optional delay before the items can be claimed again.</param>
    /// <param name="cancellationToken">Token the caller can use to cancel the release.</param>
    /// <returns>A task that completes when all items have been returned to the queue.</returns>
    /// <remarks>The default implementation calls <see cref="ReleaseAsync"/> for each item in order.</remarks>
    async Task ReleaseBatchAsync(IReadOnlyList<WorkItem<T>> items, TimeSpan? delay, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        for (var i = 0; i < items.Count; i++)
        {
            await ReleaseAsync(items[i], delay, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Returns <paramref name="item"/> to the queue without counting this claim as a processing attempt.
    /// Use it when the item was claimed but not processed, for example on a graceful shutdown.
    /// </summary>
    /// <param name="item">Item to return.</param>
    /// <param name="delay">Optional delay before the item can be claimed again.</param>
    /// <param name="cancellationToken">Token the caller can use to cancel the return.</param>
    /// <returns>A task that completes when <paramref name="item"/> is back on the queue.</returns>
    /// <remarks>
    /// <para>
    /// Queues that count attempts decrease <see cref="WorkItem{T}.Attempt"/> by one, never below zero, so the next claim
    /// reports the same attempt number. <see cref="ReleaseAsync"/> keeps the attempt counted and is the right call after a failed attempt.
    /// </para>
    /// <para>The default implementation calls <see cref="ReleaseAsync"/>, so a custom queue keeps its current behavior.</para>
    /// </remarks>
    Task ReturnUnprocessedAsync(WorkItem<T> item, TimeSpan? delay, CancellationToken cancellationToken) =>
        ReleaseAsync(item, delay, cancellationToken);

    /// <summary>
    /// Returns every item in <paramref name="items"/> to the queue without counting these claims as processing attempts.
    /// </summary>
    /// <param name="items">Items to return. They may come from different claims.</param>
    /// <param name="delay">Optional delay before the items can be claimed again.</param>
    /// <param name="cancellationToken">Token the caller can use to cancel the return.</param>
    /// <returns>A task that completes when all items have been returned to the queue.</returns>
    /// <remarks>
    /// The default implementation calls <see cref="ReleaseBatchAsync"/>, so a custom queue keeps its current behavior.
    /// See <see cref="ReturnUnprocessedAsync"/>.
    /// </remarks>
    Task ReturnUnprocessedBatchAsync(IReadOnlyList<WorkItem<T>> items, TimeSpan? delay, CancellationToken cancellationToken) =>
        ReleaseBatchAsync(items, delay, cancellationToken);

    /// <summary>
    /// Items that are not completed and not quarantined, including leased and delayed ones when the implementation counts them as waiting.
    /// Null means this queue does not report a depth. The default is null.
    /// </summary>
    /// <param name="cancellationToken">Token the caller can use to cancel the count.</param>
    /// <returns>
    /// The number of items that are not completed and not quarantined, or <see langword="null"/> when this queue does not report a depth.
    /// </returns>
    /// <remarks>The default implementation returns <c>Task.FromResult&lt;long?&gt;(null)</c>.</remarks>
    Task<long?> GetPendingCountAsync(CancellationToken cancellationToken) => Task.FromResult<long?>(null);

    /// <summary>
    /// Indicates whether this queue implements lease renewal via <see cref="RenewLeaseAsync"/> and <see cref="RenewLeaseBatchAsync"/>.
    /// The default is <see langword="false"/>.
    /// </summary>
    bool SupportsLeaseRenewal => false;

    /// <summary>
    /// Extends the lease on <paramref name="item"/> when this caller still holds it.
    /// The default implementation does not renew and returns <see langword="null"/>.
    /// </summary>
    /// <param name="item">Item returned by <see cref="ClaimAsync"/>.</param>
    /// <param name="leaseDuration">How long the renewed lease lasts from the current clock time.</param>
    /// <param name="cancellationToken">Token the caller can use to cancel the renew.</param>
    /// <returns>The new lease end, or <see langword="null"/> when this queue does not renew leases or the lease is no longer current.</returns>
    Task<DateTimeOffset?> RenewLeaseAsync(WorkItem<T> item, TimeSpan leaseDuration, CancellationToken cancellationToken) =>
        Task.FromResult<DateTimeOffset?>(null);

    /// <summary>
    /// Extends the lease on every item in <paramref name="items"/> that this caller still holds.
    /// The default implementation calls <see cref="RenewLeaseAsync"/> for each item in order.
    /// </summary>
    /// <param name="items">Items returned by <see cref="ClaimAsync"/>.</param>
    /// <param name="leaseDuration">How long each renewed lease lasts from the current clock time.</param>
    /// <param name="cancellationToken">Token the caller can use to cancel the renewal.</param>
    /// <returns>
    /// A dictionary mapping each renewed item's <see cref="WorkItem{T}.Id"/> to its new lease end.
    /// Items whose lease is no longer current or could not be renewed are omitted.
    /// </returns>
    async Task<IReadOnlyDictionary<string, DateTimeOffset>> RenewLeaseBatchAsync(
        IReadOnlyList<WorkItem<T>> items,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (leaseDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(leaseDuration), "Lease duration must be positive.");
        }

        if (items.Count == 0)
        {
            return new Dictionary<string, DateTimeOffset>(0, StringComparer.Ordinal);
        }

        var renewed = new Dictionary<string, DateTimeOffset>(items.Count, StringComparer.Ordinal);
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i] ?? throw new ArgumentException("Batch items must not contain null.", nameof(items));
            var until = await RenewLeaseAsync(item, leaseDuration, cancellationToken).ConfigureAwait(false);
            if (until is { } newLeaseUntil)
            {
                renewed[item.Id] = newLeaseUntil;
            }
        }

        return renewed;
    }
}
