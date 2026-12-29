using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using WorkerKit.Abstractions.Pipeline;
using WorkerKit.Abstractions.Queues;

namespace WorkerKit.Hosting.Pipeline;

/// <summary>
/// Thread-safe bounded in-memory FIFO queue supporting backpressure modes, pinned batch partial acknowledgment,
/// dead-lettering, and <see cref="IWorkQueueWriter{T}"/> interoperability.
/// </summary>
/// <typeparam name="T">Payload type.</typeparam>
public sealed class BoundedMemoryQueue<T> : IBatchMessageQueue<T>, IWorkQueueWriter<T>
{
    private readonly object _gate = new();
    private readonly LinkedList<T> _items = new();
    private readonly Queue<TaskCompletionSource<bool>> _readWaiters = new();
    private readonly Queue<TaskCompletionSource<bool>> _writeWaiters = new();
    private readonly BoundedQueueOptions _options;
    private readonly IMessageDeadLetterSink<T> _deadLetterSink;
    private readonly TimeProvider _timeProvider;

    private int _pinnedCount;
    private bool _hasActiveBatch;
    private long _batchId;
    private long _enqueuedCount;
    private long _droppedCount;
    private long _completedCount;
    private long _deadLetteredCount;
    private long _nextItemId;
    private bool _completed;

    /// <summary>Creates a new bounded in-memory queue.</summary>
    /// <param name="name">Logical queue name.</param>
    /// <param name="options">Optional queue settings. Null uses defaults.</param>
    /// <param name="deadLetterSink">Optional dead-letter sink. Null creates an <see cref="InMemoryDeadLetterSink{T}"/>.</param>
    /// <param name="timeProvider">Optional clock used for dead-letter timestamps. Null uses <see cref="TimeProvider.System"/>.</param>
    public BoundedMemoryQueue(
        string name,
        BoundedQueueOptions? options = null,
        IMessageDeadLetterSink<T>? deadLetterSink = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var resolved = options ?? new BoundedQueueOptions();
        if (resolved.Capacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Capacity must be greater than zero.");
        }

        if (resolved.EnqueueTimeout is { } timeout && timeout < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "EnqueueTimeout must not be negative.");
        }

        if (resolved.DeadLetterCapacity < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "DeadLetterCapacity must not be negative.");
        }

        Name = name.Trim();
        _options = new BoundedQueueOptions
        {
            Capacity = resolved.Capacity,
            FullMode = resolved.FullMode,
            EnqueueTimeout = resolved.EnqueueTimeout,
            DeadLetterCapacity = resolved.DeadLetterCapacity,
        };
        _deadLetterSink = deadLetterSink ?? new InMemoryDeadLetterSink<T>(_options.DeadLetterCapacity);
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Dead-letter sink receiving items removed via <see cref="DeadLetterAsync"/>.</summary>
    public IMessageDeadLetterSink<T> DeadLetterSink => _deadLetterSink;

    /// <inheritdoc />
    public string Name { get; }

    /// <inheritdoc />
    public int Capacity => _options.Capacity;

    /// <inheritdoc />
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _items.Count;
            }
        }
    }

    /// <inheritdoc />
    public long EnqueuedCount => Interlocked.Read(ref _enqueuedCount);

    /// <inheritdoc />
    public long DroppedCount => Interlocked.Read(ref _droppedCount);

    /// <inheritdoc />
    public long CompletedCount => Interlocked.Read(ref _completedCount);

    /// <inheritdoc />
    public long DeadLetteredCount => Interlocked.Read(ref _deadLetteredCount);

    /// <inheritdoc />
    public bool IsCompleted
    {
        get
        {
            lock (_gate)
            {
                return _completed;
            }
        }
    }

    /// <inheritdoc />
    public MessageEnqueueResult TryEnqueue(T item)
    {
        lock (_gate)
        {
            if (_completed)
            {
                return MessageEnqueueResult.Completed;
            }

            if (_items.Count < _options.Capacity)
            {
                _items.AddLast(item);
                Interlocked.Increment(ref _enqueuedCount);
                SignalOneLocked(_readWaiters);
                return MessageEnqueueResult.Enqueued;
            }

            return HandleFullLocked(item, allowWait: false);
        }
    }

    /// <inheritdoc />
    public async ValueTask<MessageEnqueueResult> EnqueueAsync(T item, CancellationToken cancellationToken = default)
    {
        CancellationTokenSource? timeoutCts = null;
        CancellationToken effectiveToken = cancellationToken;
        if (_options.FullMode == BoundedQueueFullMode.Wait && _options.EnqueueTimeout is { } timeout)
        {
            timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeout);
            effectiveToken = timeoutCts.Token;
        }

        try
        {
            while (true)
            {
                TaskCompletionSource<bool>? waiter = null;
                lock (_gate)
                {
                    if (_completed)
                    {
                        return MessageEnqueueResult.Completed;
                    }

                    if (_items.Count < _options.Capacity)
                    {
                        _items.AddLast(item);
                        Interlocked.Increment(ref _enqueuedCount);
                        SignalOneLocked(_readWaiters);
                        return MessageEnqueueResult.Enqueued;
                    }

                    if (_options.FullMode != BoundedQueueFullMode.Wait)
                    {
                        return HandleFullLocked(item, allowWait: false);
                    }

                    if (effectiveToken.IsCancellationRequested)
                    {
                        if (timeoutCts is not null && !cancellationToken.IsCancellationRequested)
                        {
                            Interlocked.Increment(ref _droppedCount);
                            return MessageEnqueueResult.DroppedWrite;
                        }

                        cancellationToken.ThrowIfCancellationRequested();
                    }

                    waiter = CreateWaiterLocked(_writeWaiters);
                }

                try
                {
                    await WaitWithCancellationAsync(waiter, effectiveToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (timeoutCts is not null && !cancellationToken.IsCancellationRequested)
                {
                    Interlocked.Increment(ref _droppedCount);
                    return MessageEnqueueResult.DroppedWrite;
                }
            }
        }
        finally
        {
            timeoutCts?.Dispose();
        }
    }

    /// <inheritdoc />
    public bool TryDequeue([MaybeNullWhen(false)] out T item)
    {
        lock (_gate)
        {
            if (_hasActiveBatch)
            {
                throw new InvalidOperationException(
                    "Cannot dequeue while a batch is pinned. Acknowledge or release the active batch first.");
            }

            if (_items.First is null)
            {
                item = default;
                return false;
            }

            item = _items.First.Value;
            _items.RemoveFirst();
            Interlocked.Increment(ref _completedCount);
            SignalOneLocked(_writeWaiters);
            return true;
        }
    }

    /// <inheritdoc />
    public async ValueTask<T> DequeueAsync(CancellationToken cancellationToken = default)
    {
        while (true)
        {
            TaskCompletionSource<bool>? waiter = null;
            lock (_gate)
            {
                if (_hasActiveBatch)
                {
                    throw new InvalidOperationException(
                        "Cannot dequeue while a batch is pinned. Acknowledge or release the active batch first.");
                }

                if (_items.First is not null)
                {
                    var value = _items.First.Value;
                    _items.RemoveFirst();
                    Interlocked.Increment(ref _completedCount);
                    SignalOneLocked(_writeWaiters);
                    return value;
                }

                if (_completed)
                {
                    throw new InvalidOperationException($"Queue '{Name}' is completed and empty.");
                }

                waiter = CreateWaiterLocked(_readWaiters);
            }

            await WaitWithCancellationAsync(waiter, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<T> ReadAllAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        while (true)
        {
            TaskCompletionSource<bool>? waiter = null;
            T value = default!;
            var hasValue = false;

            lock (_gate)
            {
                if (_hasActiveBatch)
                {
                    throw new InvalidOperationException(
                        "Cannot read while a batch is pinned. Acknowledge or release the active batch first.");
                }

                if (_items.First is not null)
                {
                    value = _items.First.Value;
                    _items.RemoveFirst();
                    Interlocked.Increment(ref _completedCount);
                    SignalOneLocked(_writeWaiters);
                    hasValue = true;
                }
                else if (_completed)
                {
                    yield break;
                }
                else
                {
                    waiter = CreateWaiterLocked(_readWaiters);
                }
            }

            if (hasValue)
            {
                yield return value;
                continue;
            }

            await WaitWithCancellationAsync(waiter!, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public ValueTask<MessageBatch<T>> PeekBatchAsync(int maxCount) =>
        PeekBatchAsync(maxCount, Timeout.InfiniteTimeSpan, CancellationToken.None);

    /// <inheritdoc />
    public ValueTask<MessageBatch<T>> PeekBatchAsync(int maxCount, CancellationToken cancellationToken) =>
        PeekBatchAsync(maxCount, Timeout.InfiniteTimeSpan, cancellationToken);

    /// <inheritdoc />
    public async ValueTask<MessageBatch<T>> PeekBatchAsync(
        int maxCount,
        TimeSpan waitTimeout,
        CancellationToken cancellationToken = default)
    {
        if (maxCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCount), "maxCount must be at least 1.");
        }

        if (waitTimeout < TimeSpan.Zero && waitTimeout != Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentOutOfRangeException(
                nameof(waitTimeout),
                "waitTimeout must be non-negative or Timeout.InfiniteTimeSpan.");
        }

        DateTimeOffset? deadline = waitTimeout == Timeout.InfiniteTimeSpan
            ? null
            : _timeProvider.GetUtcNow() + waitTimeout;

        while (true)
        {
            TaskCompletionSource<bool>? waiter = null;
            TimeSpan remaining = Timeout.InfiniteTimeSpan;

            lock (_gate)
            {
                if (_hasActiveBatch)
                {
                    throw new InvalidOperationException(
                        $"Queue '{Name}' already has an active pinned batch. BoundedMemoryQueue supports only a single active consumer to preserve strict FIFO ordering and partial acknowledgment. For competing consumers, use IWorkQueue<T> (InMemoryWorkQueue<T> or SqlWorkQueue<T>); for fan-out to multiple independent consumers, use MessageRouter<T> with a separate BoundedMemoryQueue<T> per consumer.");
                }

                if (_items.Count > 0)
                {
                    var take = Math.Min(maxCount, _items.Count);
                    var batchItems = new T[take];
                    var node = _items.First;
                    for (var i = 0; i < take && node is not null; i++)
                    {
                        batchItems[i] = node.Value;
                        node = node.Next;
                    }

                    _pinnedCount = take;
                    _hasActiveBatch = true;
                    _batchId++;
                    return new MessageBatch<T>(batchItems, _batchId, _completed && take == _items.Count);
                }

                if (_completed)
                {
                    return new MessageBatch<T>([], _batchId, IsCompleted: true);
                }

                cancellationToken.ThrowIfCancellationRequested();

                if (deadline is { } dl)
                {
                    remaining = dl - _timeProvider.GetUtcNow();
                    if (remaining <= TimeSpan.Zero)
                    {
                        return new MessageBatch<T>([], _batchId, IsCompleted: false);
                    }
                }

                waiter = CreateWaiterLocked(_readWaiters);
            }

            if (deadline is not null)
            {
                using var timer = _timeProvider.CreateTimer(
                    static state => ((TaskCompletionSource<bool>)state!).TrySetResult(false),
                    waiter,
                    remaining,
                    Timeout.InfiniteTimeSpan);
                await WaitWithCancellationAsync(waiter, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await WaitWithCancellationAsync(waiter, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc />
    public ValueTask AcknowledgeAsync(int count, CancellationToken cancellationToken = default)
    {
        if (count < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(count), "Acknowledge count must not be negative.");
        }

        lock (_gate)
        {
            if (!_hasActiveBatch)
            {
                throw new InvalidOperationException("No active batch to acknowledge.");
            }

            if (count > _pinnedCount)
            {
                throw new ArgumentOutOfRangeException(nameof(count), $"Cannot acknowledge {count} items when only {_pinnedCount} are pinned.");
            }

            for (var i = 0; i < count; i++)
            {
                _items.RemoveFirst();
            }

            if (count > 0)
            {
                Interlocked.Add(ref _completedCount, count);
                SignalManyLocked(_writeWaiters, count);
            }

            _pinnedCount = 0;
            _hasActiveBatch = false;
            if (_items.Count > 0)
            {
                SignalOneLocked(_readWaiters);
            }
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Removes the first <paramref name="count"/> pinned items as completed while keeping any remaining
    /// items pinned in the active batch. Ends the active batch when all pinned items have been handled.
    /// </summary>
    internal ValueTask AcknowledgePrefixAsync(int count, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (count < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(count), "Acknowledge count must not be negative.");
        }

        lock (_gate)
        {
            if (!_hasActiveBatch)
            {
                throw new InvalidOperationException("No active batch to acknowledge.");
            }

            if (count > _pinnedCount)
            {
                throw new ArgumentOutOfRangeException(nameof(count), $"Cannot acknowledge {count} items when only {_pinnedCount} are pinned.");
            }

            for (var i = 0; i < count; i++)
            {
                _items.RemoveFirst();
            }

            if (count > 0)
            {
                Interlocked.Add(ref _completedCount, count);
                SignalManyLocked(_writeWaiters, count);
            }

            _pinnedCount -= count;
            if (_pinnedCount == 0)
            {
                _hasActiveBatch = false;
                if (_items.Count > 0)
                {
                    SignalOneLocked(_readWaiters);
                }
            }
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public async ValueTask DeadLetterAsync(int count, string reason, CancellationToken cancellationToken = default)
    {
        if (count < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(count), "Dead-letter count must be at least 1.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        T[] removed;
        lock (_gate)
        {
            if (!_hasActiveBatch)
            {
                throw new InvalidOperationException("No active batch to dead-letter from.");
            }

            if (count > _pinnedCount)
            {
                throw new ArgumentOutOfRangeException(nameof(count), $"Cannot dead-letter {count} items when only {_pinnedCount} are pinned.");
            }

            removed = new T[count];
            for (var i = 0; i < count; i++)
            {
                removed[i] = _items.First!.Value;
                _items.RemoveFirst();
            }

            _pinnedCount -= count;
            if (_pinnedCount == 0)
            {
                _hasActiveBatch = false;
                if (_items.Count > 0)
                {
                    SignalOneLocked(_readWaiters);
                }
            }

            Interlocked.Add(ref _deadLetteredCount, count);
            SignalManyLocked(_writeWaiters, count);
        }

        var now = _timeProvider.GetUtcNow();
        for (var i = 0; i < removed.Length; i++)
        {
            await _deadLetterSink.DeadLetterAsync(
                new DeadLetterEntry<T>(Name, removed[i], reason, now),
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public ValueTask ReleaseBatchAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_hasActiveBatch)
            {
                return ValueTask.CompletedTask;
            }

            _pinnedCount = 0;
            _hasActiveBatch = false;
            if (_items.Count > 0)
            {
                SignalOneLocked(_readWaiters);
            }
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public void Complete()
    {
        lock (_gate)
        {
            if (_completed)
            {
                return;
            }

            _completed = true;
            SignalAllLocked(_readWaiters);
            SignalAllLocked(_writeWaiters);
        }
    }

    /// <inheritdoc />
    async Task<string> IWorkQueueWriter<T>.EnqueueAsync(
        T payload,
        WorkItemEnqueueOptions? options,
        CancellationToken cancellationToken)
    {
        var result = await EnqueueAsync(payload, cancellationToken).ConfigureAwait(false);
        if (result is MessageEnqueueResult.Enqueued or MessageEnqueueResult.DroppedOldest)
        {
            return Interlocked.Increment(ref _nextItemId).ToString(CultureInfo.InvariantCulture);
        }

        throw new WorkQueueFullException(Name, Capacity, $"Bounded queue '{Name}' rejected enqueue ({result}).");
    }

    /// <inheritdoc />
    async Task<IReadOnlyList<string>> IWorkQueueWriter<T>.EnqueueBatchAsync(
        IReadOnlyList<(T Payload, WorkItemEnqueueOptions? Options)> items,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
        {
            return [];
        }

        var ids = new string[items.Count];
        for (var i = 0; i < items.Count; i++)
        {
            ids[i] = await ((IWorkQueueWriter<T>)this).EnqueueAsync(items[i].Payload, items[i].Options, cancellationToken)
                .ConfigureAwait(false);
        }

        return ids;
    }

    private MessageEnqueueResult HandleFullLocked(T item, bool allowWait)
    {
        if (allowWait)
        {
            return MessageEnqueueResult.DroppedWrite;
        }

        switch (_options.FullMode)
        {
            case BoundedQueueFullMode.DropNewest:
                Interlocked.Increment(ref _droppedCount);
                return MessageEnqueueResult.DroppedNewest;

            case BoundedQueueFullMode.DropOldest:
                // Only evict the oldest unpeeked item so pinned batch items are never corrupted.
                if (_items.Count <= _pinnedCount)
                {
                    Interlocked.Increment(ref _droppedCount);
                    return MessageEnqueueResult.DroppedWrite;
                }

                var node = _items.First;
                for (var i = 0; i < _pinnedCount && node is not null; i++)
                {
                    node = node.Next;
                }

                if (node is null)
                {
                    Interlocked.Increment(ref _droppedCount);
                    return MessageEnqueueResult.DroppedWrite;
                }

                _items.Remove(node);
                _items.AddLast(item);
                Interlocked.Increment(ref _droppedCount);
                Interlocked.Increment(ref _enqueuedCount);
                SignalOneLocked(_readWaiters);
                return MessageEnqueueResult.DroppedOldest;

            case BoundedQueueFullMode.DropWrite:
            case BoundedQueueFullMode.Wait:
            default:
                Interlocked.Increment(ref _droppedCount);
                return MessageEnqueueResult.DroppedWrite;
        }
    }

    private static TaskCompletionSource<bool> CreateWaiterLocked(Queue<TaskCompletionSource<bool>> queue)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.Enqueue(tcs);
        return tcs;
    }

    private static void SignalOneLocked(Queue<TaskCompletionSource<bool>> queue)
    {
        while (queue.Count > 0)
        {
            var waiter = queue.Dequeue();
            if (waiter.TrySetResult(true))
            {
                return;
            }
        }
    }

    private static void SignalManyLocked(Queue<TaskCompletionSource<bool>> queue, int count)
    {
        var signaled = 0;
        while (signaled < count && queue.Count > 0)
        {
            var waiter = queue.Dequeue();
            if (waiter.TrySetResult(true))
            {
                signaled++;
            }
        }
    }

    private static void SignalAllLocked(Queue<TaskCompletionSource<bool>> queue)
    {
        while (queue.Count > 0)
        {
            queue.Dequeue().TrySetResult(true);
        }
    }

    private static async Task WaitWithCancellationAsync(TaskCompletionSource<bool> waiter, CancellationToken cancellationToken)
    {
        if (!cancellationToken.CanBeCanceled)
        {
            await waiter.Task.ConfigureAwait(false);
            return;
        }

        using var registration = cancellationToken.Register(
            static state => ((TaskCompletionSource<bool>)state!).TrySetCanceled(),
            waiter);
        await waiter.Task.ConfigureAwait(false);
    }
}
