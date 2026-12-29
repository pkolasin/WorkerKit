using System.Collections.ObjectModel;
using WorkerKit.Abstractions.Options;
using WorkerKit.Abstractions.Queues;
using WorkerKit.Hosting.Pipeline;

namespace WorkerKit.Hosting.Workers;

/// <summary>
/// Unified batch handle passed to <see cref="BatchQueueWorker{T}.ProcessBatchAsync"/> over either
/// <see cref="IWorkQueue{T}"/> or <see cref="IBatchMessageQueue{T}"/>.
/// Supports cursor-based prefix acknowledgment, dead-lettering, and releasing remaining items with consistent semantics across both queue models.
/// </summary>
/// <typeparam name="T">Payload type.</typeparam>
public sealed class QueueBatchContext<T>
{
    private readonly IWorkQueue<T>? _workQueue;
    private readonly IBatchMessageQueue<T>? _batchQueue;
    private readonly WorkItem<T>[]? _workItems;
    private readonly ReadOnlyCollection<WorkItem<T>>? _workItemsView;
    private readonly bool[]? _lost;
    private readonly SemaphoreSlim _settlementGate = new(1, 1);
    private readonly CancellationToken _batchCancellationToken;
    private volatile bool _leaseLost;
    private int _headIndex;
    private int _remaining;
    private int _completedCount;
    private int _deferredBatchAckCount;

    internal QueueBatchContext(
        IWorkQueue<T> workQueue,
        IReadOnlyList<WorkItem<T>> workItems,
        CancellationToken batchCancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(workQueue);
        ArgumentNullException.ThrowIfNull(workItems);
        _workQueue = workQueue;
        _batchCancellationToken = batchCancellationToken;
        _workItems = new WorkItem<T>[workItems.Count];
        _lost = new bool[workItems.Count];
        var payloads = new T[workItems.Count];
        for (var i = 0; i < workItems.Count; i++)
        {
            var item = workItems[i] ?? throw new ArgumentException("Batch items must not contain null.", nameof(workItems));
            _workItems[i] = item;
            payloads[i] = item.Payload;
        }

        _workItemsView = new ReadOnlyCollection<WorkItem<T>>(_workItems);
        Items = payloads;
        _remaining = workItems.Count;
    }

    internal QueueBatchContext(IBatchMessageQueue<T> batchQueue, MessageBatch<T> batch)
    {
        ArgumentNullException.ThrowIfNull(batchQueue);
        ArgumentNullException.ThrowIfNull(batch);
        _batchQueue = batchQueue;
        Items = batch.Items;
        IsCompleted = batch.IsCompleted;
        _remaining = batch.Items.Count;
    }

    /// <summary>Payloads in batch order.</summary>
    public IReadOnlyList<T> Items { get; }

    /// <summary>
    /// Underlying claimed <see cref="WorkItem{T}"/> entries (including IDs, attempts, partition keys, leases, and headers)
    /// when backed by <see cref="IWorkQueue{T}"/>, or <see langword="null"/> when backed by <see cref="IBatchMessageQueue{T}"/>.
    /// Updated in place when automatic lease renewal extends leases.
    /// </summary>
    public IReadOnlyList<WorkItem<T>>? WorkItems => _workItemsView;

    /// <summary>Total number of items originally in this batch.</summary>
    public int Count => Items.Count;

    /// <summary>Number of items in this batch not yet acknowledged, dead-lettered, or released.</summary>
    public int RemainingCount => _remaining;

    /// <summary>
    /// <see langword="true"/> when backed by a completed <see cref="IBatchMessageQueue{T}"/> and no more items will arrive after this batch;
    /// otherwise <see langword="false"/>.
    /// </summary>
    public bool IsCompleted { get; }

    internal int CompletedCount => _completedCount;

    internal bool HasReleasedItems { get; private set; }

    internal bool HasAcknowledgedOrDeadLettered { get; private set; }

    internal TimeSpan? RequestedReleaseDelay { get; private set; }

    internal bool IsLeaseLost => _leaseLost;

    /// <summary>
    /// Completes the next <paramref name="count"/> remaining items from the head of the batch and leaves any remaining items
    /// open in the batch for subsequent <see cref="AcknowledgeAsync"/>, <see cref="DeadLetterAsync"/>, <see cref="ReleaseRemainingAsync"/>,
    /// or default end-of-batch settlement.
    /// </summary>
    /// <param name="count">Number of remaining items from the head of the batch to complete (0 through <see cref="RemainingCount"/>).</param>
    /// <param name="cancellationToken">Token the caller can use to cancel the operation.</param>
    /// <returns>A task that completes when the prefix has been acknowledged.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is negative or greater than <see cref="RemainingCount"/>.</exception>
    /// <remarks>
    /// On <see cref="IWorkQueue{T}"/> and <see cref="BoundedMemoryQueue{T}"/>, the acknowledged prefix is completed and removed immediately
    /// while the remainder stays claimed or pinned (and when automatic lease renewal is active on <see cref="IWorkQueue{T}"/>, acknowledged
    /// prefixes stop being renewed while unsettled remainders keep renewing). On custom <see cref="IBatchMessageQueue{T}"/> implementations
    /// that only expose batch-ending <see cref="IBatchMessageQueue{T}.AcknowledgeAsync"/>, partial prefix acknowledgments are deferred until
    /// the batch finishes or releases so the remaining items stay pinned without being released and re-peeked.
    /// </remarks>
    public async Task AcknowledgeAsync(int count, CancellationToken cancellationToken = default)
    {
        await _settlementGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_leaseLost)
            {
                throw new OperationCanceledException("Batch lease was lost.", _batchCancellationToken);
            }

            if (count < 0 || count > _remaining)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(count),
                    $"Acknowledge count {count} must be between 0 and RemainingCount ({_remaining}).");
            }

            if (count == 0)
            {
                return;
            }

            if (_batchQueue is not null)
            {
                if (_batchQueue is BoundedMemoryQueue<T> bounded)
                {
                    await bounded.AcknowledgePrefixAsync(count, cancellationToken).ConfigureAwait(false);
                }
                else if (count == _remaining)
                {
                    await _batchQueue.AcknowledgeAsync(_deferredBatchAckCount + count, cancellationToken).ConfigureAwait(false);
                    _deferredBatchAckCount = 0;
                }
                else
                {
                    // Custom IBatchMessageQueue<T>.AcknowledgeAsync unpins the remainder; defer until batch end or release.
                    _deferredBatchAckCount += count;
                }
            }
            else
            {
                var toComplete = SliceWorkItems(_headIndex, count);
                await _workQueue!.CompleteBatchAsync(toComplete, cancellationToken).ConfigureAwait(false);
            }

            _completedCount += count;
            HasAcknowledgedOrDeadLettered = true;
            _headIndex += count;
            _remaining -= count;
        }
        finally
        {
            _settlementGate.Release();
        }
    }

    /// <summary>
    /// Moves or quarantines the next <paramref name="count"/> remaining items from the head of the batch into the dead-letter sink or quarantine.
    /// Any remaining items stay active in the batch.
    /// </summary>
    /// <param name="count">Number of remaining items from the head of the batch to dead-letter (1 through <see cref="RemainingCount"/>).</param>
    /// <param name="reason">Human-readable failure reason.</param>
    /// <param name="cancellationToken">Token the caller can use to cancel the operation.</param>
    /// <returns>A task that completes when the items have been dead-lettered.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is less than 1 or greater than <see cref="RemainingCount"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="reason"/> is null or whitespace.</exception>
    /// <exception cref="NotSupportedException">
    /// Called after a partial <see cref="AcknowledgeAsync"/> on a custom <see cref="IBatchMessageQueue{T}"/> that does not support
    /// in-place prefix acknowledgment without unpinning the remainder.
    /// </exception>
    public async Task DeadLetterAsync(int count, string reason, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        await _settlementGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_leaseLost)
            {
                throw new OperationCanceledException("Batch lease was lost.", _batchCancellationToken);
            }

            if (count < 1 || count > _remaining)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(count),
                    $"DeadLetter count {count} must be between 1 and RemainingCount ({_remaining}).");
            }

            if (_batchQueue is not null)
            {
                if (_deferredBatchAckCount > 0)
                {
                    throw new NotSupportedException(
                        "DeadLetterAsync cannot follow a partial AcknowledgeAsync in the same batch on a custom IBatchMessageQueue<T> implementation that does not support in-place prefix acknowledgment. Use BoundedMemoryQueue<T> or IWorkQueue<T>.");
                }

                await _batchQueue.DeadLetterAsync(count, reason, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                for (var i = 0; i < count; i++)
                {
                    await _workQueue!.FailAsync(_workItems![_headIndex + i], reason, cancellationToken).ConfigureAwait(false);
                }
            }

            HasAcknowledgedOrDeadLettered = true;
            _headIndex += count;
            _remaining -= count;
        }
        finally
        {
            _settlementGate.Release();
        }
    }

    /// <summary>
    /// Releases all remaining unhandled items back to the queue, ending the active batch.
    /// </summary>
    /// <param name="delay">
    /// Optional delay before the released items are retried. Applied per item on <see cref="IWorkQueue{T}"/>
    /// and as worker sleep backoff before the next peek on <see cref="IBatchMessageQueue{T}"/>.
    /// </param>
    /// <param name="cancellationToken">Token the caller can use to cancel the operation.</param>
    /// <returns>A task that completes when all remaining items have been released.</returns>
    public async Task ReleaseRemainingAsync(TimeSpan? delay = null, CancellationToken cancellationToken = default)
    {
        await _settlementGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_leaseLost)
            {
                throw new OperationCanceledException("Batch lease was lost.", _batchCancellationToken);
            }

            if (_remaining == 0)
            {
                return;
            }

            if (_batchQueue is not null)
            {
                if (_deferredBatchAckCount > 0)
                {
                    await _batchQueue.AcknowledgeAsync(_deferredBatchAckCount, cancellationToken).ConfigureAwait(false);
                    _deferredBatchAckCount = 0;
                }
                else
                {
                    await _batchQueue.ReleaseBatchAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            else
            {
                var toRelease = SliceWorkItems(_headIndex, _remaining);
                await _workQueue!.ReleaseBatchAsync(toRelease, delay, cancellationToken).ConfigureAwait(false);
            }

            HasReleasedItems = true;
            RequestedReleaseDelay = delay;
            _headIndex += _remaining;
            _remaining = 0;
        }
        finally
        {
            _settlementGate.Release();
        }
    }

    internal async Task CompleteRemainingAsync(CancellationToken cancellationToken)
    {
        if (_remaining == 0)
        {
            if (_deferredBatchAckCount > 0 && _batchQueue is not null)
            {
                await _settlementGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    if (_deferredBatchAckCount > 0)
                    {
                        await _batchQueue.AcknowledgeAsync(_deferredBatchAckCount, cancellationToken).ConfigureAwait(false);
                        _deferredBatchAckCount = 0;
                    }
                }
                finally
                {
                    _settlementGate.Release();
                }
            }

            return;
        }

        await AcknowledgeAsync(_remaining, cancellationToken).ConfigureAwait(false);
    }

    internal async Task FailOrRetryRemainingAsync(
        Exception exception,
        QueueWorkerOptions options,
        int consecutiveBatchFailures,
        Action<int> setConsecutiveBatchFailures)
    {
        await _settlementGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (_remaining == 0)
            {
                if (_deferredBatchAckCount > 0 && _batchQueue is not null)
                {
                    await _batchQueue.AcknowledgeAsync(_deferredBatchAckCount, CancellationToken.None).ConfigureAwait(false);
                    _deferredBatchAckCount = 0;
                }

                return;
            }

            var reason = string.IsNullOrWhiteSpace(exception.Message)
                ? exception.GetType().Name
                : exception.Message;

            if (_batchQueue is not null)
            {
                var nextFailures = consecutiveBatchFailures + 1;
                if (exception is PermanentWorkItemException || nextFailures >= options.MaxAttempts)
                {
                    if (_deferredBatchAckCount > 0)
                    {
                        await _batchQueue.AcknowledgeAsync(_deferredBatchAckCount, CancellationToken.None).ConfigureAwait(false);
                        _deferredBatchAckCount = 0;
                        setConsecutiveBatchFailures(nextFailures);
                        HasReleasedItems = true;
                        RequestedReleaseDelay = ComputeRetryDelay(options, nextFailures);
                    }
                    else
                    {
                        await _batchQueue.DeadLetterAsync(_remaining, reason, CancellationToken.None).ConfigureAwait(false);
                        setConsecutiveBatchFailures(0);
                        HasAcknowledgedOrDeadLettered = true;
                    }
                }
                else
                {
                    if (_deferredBatchAckCount > 0)
                    {
                        await _batchQueue.AcknowledgeAsync(_deferredBatchAckCount, CancellationToken.None).ConfigureAwait(false);
                        _deferredBatchAckCount = 0;
                    }
                    else
                    {
                        await _batchQueue.ReleaseBatchAsync(CancellationToken.None).ConfigureAwait(false);
                    }

                    setConsecutiveBatchFailures(nextFailures);
                    HasReleasedItems = true;
                    RequestedReleaseDelay = ComputeRetryDelay(options, nextFailures);
                }

                _headIndex += _remaining;
                _remaining = 0;
                return;
            }

            for (var i = 0; i < _remaining; i++)
            {
                var index = _headIndex + i;
                if (_lost![index])
                {
                    continue;
                }

                var item = _workItems![index];
                if (exception is PermanentWorkItemException || item.Attempt >= options.MaxAttempts)
                {
                    await _workQueue!.FailAsync(item, reason, CancellationToken.None).ConfigureAwait(false);
                }
                else
                {
                    var delay = ComputeRetryDelay(options, item.Attempt);
                    await _workQueue!.ReleaseAsync(item, delay, CancellationToken.None).ConfigureAwait(false);
                }
            }

            HasReleasedItems = true;
            _headIndex += _remaining;
            _remaining = 0;
        }
        finally
        {
            _settlementGate.Release();
        }
    }

    internal async Task ReleaseRemainingOnCancelAsync()
    {
        await _settlementGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (_remaining == 0)
            {
                if (_deferredBatchAckCount > 0 && _batchQueue is not null)
                {
                    await _batchQueue.AcknowledgeAsync(_deferredBatchAckCount, CancellationToken.None).ConfigureAwait(false);
                    _deferredBatchAckCount = 0;
                }

                return;
            }

            if (_batchQueue is not null)
            {
                if (_deferredBatchAckCount > 0)
                {
                    await _batchQueue.AcknowledgeAsync(_deferredBatchAckCount, CancellationToken.None).ConfigureAwait(false);
                    _deferredBatchAckCount = 0;
                }
                else
                {
                    await _batchQueue.ReleaseBatchAsync(CancellationToken.None).ConfigureAwait(false);
                }
            }
            else
            {
                var toRelease = SliceWorkItems(_headIndex, _remaining);
                await _workQueue!.ReleaseBatchAsync(toRelease, delay: null, CancellationToken.None).ConfigureAwait(false);
            }

            _headIndex += _remaining;
            _remaining = 0;
        }
        finally
        {
            _settlementGate.Release();
        }
    }

    internal async Task<BatchRenewalOutcome> RenewRemainingAsync(
        TimeSpan leaseDuration,
        CancellationToken cancellationToken)
    {
        await _settlementGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_remaining == 0 || _leaseLost)
            {
                return new BatchRenewalOutcome(HasRemaining: false, RenewedCount: 0, LostItems: []);
            }

            var toRenew = SliceWorkItems(_headIndex, _remaining);
            var renewed = await _workQueue!.RenewLeaseBatchAsync(toRenew, leaseDuration, cancellationToken)
                .ConfigureAwait(false);

            var renewedCount = 0;
            List<WorkItem<T>>? lost = null;
            for (var i = 0; i < _remaining; i++)
            {
                var index = _headIndex + i;
                var current = _workItems![index];
                if (renewed.TryGetValue(current.Id, out var newLeaseUntil))
                {
                    _workItems[index] = current with { LeaseUntil = newLeaseUntil };
                    renewedCount++;
                }
                else
                {
                    _lost![index] = true;
                    lost ??= [];
                    lost.Add(current);
                }
            }

            if (lost is { Count: > 0 })
            {
                _leaseLost = true;
                return new BatchRenewalOutcome(HasRemaining: true, RenewedCount: renewedCount, LostItems: lost.ToArray());
            }

            return new BatchRenewalOutcome(HasRemaining: true, RenewedCount: renewedCount, LostItems: []);
        }
        finally
        {
            _settlementGate.Release();
        }
    }

    internal async Task<WorkItem<T>[]> MarkAllRemainingLeaseLostAsync()
    {
        await _settlementGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (_remaining == 0)
            {
                _leaseLost = true;
                return [];
            }

            var lost = new List<WorkItem<T>>(_remaining);
            for (var i = 0; i < _remaining; i++)
            {
                var index = _headIndex + i;
                if (!_lost![index])
                {
                    _lost[index] = true;
                    lost.Add(_workItems![index]);
                }
            }

            _leaseLost = true;
            return lost.ToArray();
        }
        finally
        {
            _settlementGate.Release();
        }
    }

    internal async Task ReleaseStillHeldOnLeaseLostAsync()
    {
        await _settlementGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (_remaining == 0 || _workQueue is null)
            {
                return;
            }

            var stillHeld = new List<WorkItem<T>>(_remaining);
            for (var i = 0; i < _remaining; i++)
            {
                var index = _headIndex + i;
                if (!_lost![index])
                {
                    stillHeld.Add(_workItems![index]);
                }
            }

            if (stillHeld.Count > 0)
            {
                await _workQueue.ReleaseBatchAsync(stillHeld, delay: null, CancellationToken.None).ConfigureAwait(false);
                HasReleasedItems = true;
            }

            _headIndex += _remaining;
            _remaining = 0;
        }
        finally
        {
            _settlementGate.Release();
        }
    }

    private WorkItem<T>[] SliceWorkItems(int start, int count)
    {
        var slice = new WorkItem<T>[count];
        for (var i = 0; i < count; i++)
        {
            slice[i] = _workItems![start + i];
        }

        return slice;
    }

    private static TimeSpan ComputeRetryDelay(QueueWorkerOptions options, int attempt)
    {
        if (options.RetryDelay <= TimeSpan.Zero || attempt < 1)
        {
            return TimeSpan.Zero;
        }

        try
        {
            return options.RetryDelay * attempt;
        }
        catch (OverflowException)
        {
            return options.RetryDelay;
        }
    }

    internal readonly record struct BatchRenewalOutcome(
        bool HasRemaining,
        int RenewedCount,
        WorkItem<T>[] LostItems);
}
