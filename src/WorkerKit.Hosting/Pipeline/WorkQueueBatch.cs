using WorkerKit.Abstractions.Queues;
using WorkerKit.Hosting.Workers;

namespace WorkerKit.Hosting.Pipeline;

/// <summary>
/// Helpers for claiming and partially acknowledging batches from any <see cref="IWorkQueue{T}"/>
/// (in-memory, SQLite, PostgreSQL, or SQL Server).
/// </summary>
public static class WorkQueueBatch
{
    /// <summary>Claims up to <paramref name="max"/> items from <paramref name="queue"/> as a batch supporting partial acknowledgment.</summary>
    /// <typeparam name="T">Payload type.</typeparam>
    /// <param name="queue">Queue to claim items from.</param>
    /// <param name="max">Maximum number of items to claim.</param>
    /// <param name="leaseDuration">Lease duration for each claimed item.</param>
    /// <returns>A batch handle wrapping the claimed items.</returns>
    public static Task<WorkQueueBatch<T>> ClaimAsync<T>(
        IWorkQueue<T> queue,
        int max,
        TimeSpan leaseDuration) =>
        ClaimAsync(queue, max, leaseDuration, CancellationToken.None);

    /// <summary>Claims up to <paramref name="max"/> items from <paramref name="queue"/> as a batch supporting partial acknowledgment.</summary>
    /// <typeparam name="T">Payload type.</typeparam>
    /// <param name="queue">Queue to claim items from.</param>
    /// <param name="max">Maximum number of items to claim.</param>
    /// <param name="leaseDuration">Lease duration for each claimed item.</param>
    /// <param name="cancellationToken">Token the caller can use to cancel the claim.</param>
    /// <returns>A batch handle wrapping the claimed items.</returns>
    public static async Task<WorkQueueBatch<T>> ClaimAsync<T>(
        IWorkQueue<T> queue,
        int max,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(queue);
        if (max < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(max), "max must be at least 1.");
        }

        var items = await queue.ClaimAsync(max, leaseDuration, cancellationToken).ConfigureAwait(false);
        return new WorkQueueBatch<T>(queue, items);
    }

    /// <summary>
    /// Claims up to <paramref name="max"/> items from <paramref name="queue"/>, polling up to <paramref name="waitTimeout"/>
    /// when the queue is initially empty.
    /// </summary>
    /// <typeparam name="T">Payload type.</typeparam>
    /// <param name="queue">Queue to claim items from.</param>
    /// <param name="max">Maximum number of items to claim.</param>
    /// <param name="leaseDuration">Lease duration for each claimed item.</param>
    /// <param name="waitTimeout">Maximum time to wait for items to become available. <see cref="TimeSpan.Zero"/> returns immediately.</param>
    /// <param name="cancellationToken">Token the caller can use to cancel waiting.</param>
    /// <returns>A batch handle wrapping the claimed items, or an empty batch if <paramref name="waitTimeout"/> elapsed.</returns>
    public static Task<WorkQueueBatch<T>> ClaimAsync<T>(
        IWorkQueue<T> queue,
        int max,
        TimeSpan leaseDuration,
        TimeSpan waitTimeout,
        CancellationToken cancellationToken) =>
        ClaimAsync(queue, max, leaseDuration, waitTimeout, pollInterval: null, timeProvider: null, cancellationToken);

    /// <summary>
    /// Claims up to <paramref name="max"/> items from <paramref name="queue"/>, polling up to <paramref name="waitTimeout"/>
    /// when the queue is initially empty, using optional <paramref name="pollInterval"/> and <paramref name="timeProvider"/>.
    /// </summary>
    /// <typeparam name="T">Payload type.</typeparam>
    /// <param name="queue">Queue to claim items from.</param>
    /// <param name="max">Maximum number of items to claim.</param>
    /// <param name="leaseDuration">Lease duration for each claimed item.</param>
    /// <param name="waitTimeout">Maximum time to wait for items to become available. <see cref="TimeSpan.Zero"/> returns immediately.</param>
    /// <param name="pollInterval">Optional delay between claim attempts while waiting. Null defaults to 50 ms.</param>
    /// <param name="timeProvider">Optional clock used for timeout and poll delays. Null defaults to <see cref="TimeProvider.System"/>.</param>
    /// <param name="cancellationToken">Token the caller can use to cancel waiting.</param>
    /// <returns>A batch handle wrapping the claimed items, or an empty batch if <paramref name="waitTimeout"/> elapsed.</returns>
    public static async Task<WorkQueueBatch<T>> ClaimAsync<T>(
        IWorkQueue<T> queue,
        int max,
        TimeSpan leaseDuration,
        TimeSpan waitTimeout,
        TimeSpan? pollInterval = null,
        TimeProvider? timeProvider = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(queue);
        if (max < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(max), "max must be at least 1.");
        }

        if (waitTimeout < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(waitTimeout), "waitTimeout must not be negative.");
        }

        var poll = pollInterval ?? TimeSpan.FromMilliseconds(50);
        if (poll <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(pollInterval), "pollInterval must be positive.");
        }

        var time = timeProvider ?? TimeProvider.System;
        var deadline = time.GetUtcNow() + waitTimeout;

        while (true)
        {
            var items = await queue.ClaimAsync(max, leaseDuration, cancellationToken).ConfigureAwait(false);
            if (items.Count > 0 || waitTimeout == TimeSpan.Zero)
            {
                return new WorkQueueBatch<T>(queue, items);
            }

            var remaining = deadline - time.GetUtcNow();
            if (remaining <= TimeSpan.Zero)
            {
                return new WorkQueueBatch<T>(queue, items);
            }

            var delay = remaining < poll ? remaining : poll;
            await time.Delay(delay, cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>
/// Batch handle over <see cref="IWorkQueue{T}"/> supporting prefix partial acknowledgment, per-item failure, and release of remaining items.
/// </summary>
/// <typeparam name="T">Payload type.</typeparam>
public sealed class WorkQueueBatch<T>
{
    private readonly IWorkQueue<T> _queue;
    private readonly bool[] _handled;

    /// <summary>Creates a batch handle for items already claimed from <paramref name="queue"/>.</summary>
    /// <param name="queue">Source work queue.</param>
    /// <param name="items">Claimed items in batch order.</param>
    public WorkQueueBatch(IWorkQueue<T> queue, IReadOnlyList<WorkItem<T>> items)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(items);
        _queue = queue;
        Items = items;
        _handled = new bool[items.Count];
    }

    /// <summary>Claimed items in this batch.</summary>
    public IReadOnlyList<WorkItem<T>> Items { get; }

    /// <summary>Number of items in this batch not yet completed, failed, or released.</summary>
    public int RemainingCount
    {
        get
        {
            var remaining = 0;
            for (var i = 0; i < _handled.Length; i++)
            {
                if (!_handled[i])
                {
                    remaining++;
                }
            }

            return remaining;
        }
    }

    /// <summary>
    /// Completes the first <paramref name="count"/> unhandled items via <see cref="IWorkQueue{T}.CompleteBatchAsync"/>
    /// and immediately releases any remaining unhandled items via <see cref="IWorkQueue{T}.ReleaseBatchAsync"/> with no delay.
    /// </summary>
    /// <param name="count">Number of unhandled items from the start of the batch to complete.</param>
    /// <param name="cancellationToken">Token the caller can use to cancel the operation.</param>
    /// <returns>A task that completes when completion and release finish.</returns>
    public async Task AcknowledgeAsync(int count, CancellationToken cancellationToken = default)
    {
        if (count < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(count), "Acknowledge count must not be negative.");
        }

        var toComplete = new List<WorkItem<T>>(count);
        var toCompleteIndices = new List<int>(count);
        var toRelease = new List<WorkItem<T>>();
        var toReleaseIndices = new List<int>();

        for (var i = 0; i < Items.Count; i++)
        {
            if (_handled[i])
            {
                continue;
            }

            if (toComplete.Count < count)
            {
                toComplete.Add(Items[i]);
                toCompleteIndices.Add(i);
            }
            else
            {
                toRelease.Add(Items[i]);
                toReleaseIndices.Add(i);
            }
        }

        if (toComplete.Count < count)
        {
            throw new ArgumentOutOfRangeException(
                nameof(count),
                $"Cannot acknowledge {count} items when only {toComplete.Count} unhandled items remain.");
        }

        if (toComplete.Count > 0)
        {
            await _queue.CompleteBatchAsync(toComplete, cancellationToken).ConfigureAwait(false);
            for (var i = 0; i < toCompleteIndices.Count; i++)
            {
                _handled[toCompleteIndices[i]] = true;
            }
        }

        if (toRelease.Count > 0)
        {
            await _queue.ReleaseBatchAsync(toRelease, delay: null, cancellationToken).ConfigureAwait(false);
            for (var i = 0; i < toReleaseIndices.Count; i++)
            {
                _handled[toReleaseIndices[i]] = true;
            }
        }
    }

    /// <summary>Quarantines the item at <paramref name="index"/> via <see cref="IWorkQueue{T}.FailAsync"/>.</summary>
    /// <param name="index">Zero-based index into <see cref="Items"/>.</param>
    /// <param name="reason">Human-readable failure reason.</param>
    /// <param name="cancellationToken">Token the caller can use to cancel the operation.</param>
    /// <returns>A task that completes when the item is quarantined.</returns>
    public async Task FailItemAsync(int index, string reason, CancellationToken cancellationToken = default)
    {
        if (index < 0 || index >= Items.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        if (_handled[index])
        {
            throw new InvalidOperationException($"Batch item at index {index} has already been handled.");
        }

        await _queue.FailAsync(Items[index], reason, cancellationToken).ConfigureAwait(false);
        _handled[index] = true;
    }

    /// <summary>Releases all unhandled items in this batch via <see cref="IWorkQueue{T}.ReleaseBatchAsync"/>.</summary>
    /// <param name="delay">Optional retry delay.</param>
    /// <param name="cancellationToken">Token the caller can use to cancel the operation.</param>
    /// <returns>A task that completes when all remaining items have been released.</returns>
    public async Task ReleaseRemainingAsync(TimeSpan? delay = null, CancellationToken cancellationToken = default)
    {
        var toRelease = new List<WorkItem<T>>();
        var indices = new List<int>();
        for (var i = 0; i < Items.Count; i++)
        {
            if (!_handled[i])
            {
                toRelease.Add(Items[i]);
                indices.Add(i);
            }
        }

        if (toRelease.Count == 0)
        {
            return;
        }

        await _queue.ReleaseBatchAsync(toRelease, delay, cancellationToken).ConfigureAwait(false);
        for (var i = 0; i < indices.Count; i++)
        {
            _handled[indices[i]] = true;
        }
    }
}
