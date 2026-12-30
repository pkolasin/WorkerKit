using WorkerKit.Abstractions.Queues;

namespace WorkerKit.Hosting.Queues;

/// <summary>
/// EXAMPLE queue kept in the process. It is not durable: a restart drops every item.
/// Production connectors replace <see cref="IWorkQueue{T}"/> with a database table or a broker in a separate project.
/// Claims are in enqueue order. Two items with the same <see cref="WorkItem{T}.PartitionKey"/> are never leased together.
/// </summary>
/// <typeparam name="T">Payload carried by each work item.</typeparam>
/// <remarks>
/// <see cref="TimeProvider.GetUtcNow"/> decides whether a lease has expired, when a released item becomes ready, and which items <see cref="PendingCount"/> counts.
/// </remarks>
public sealed class InMemoryWorkQueue<T> : IWorkQueue<T>, IWorkQueueWriter<T>, IQueuePendingSource
{
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly List<Entry> _items = [];
    private readonly HashSet<string> _completed = new(StringComparer.Ordinal);
    private readonly HashSet<string> _quarantined = new(StringComparer.Ordinal);
    private readonly List<DeadLetter<T>> _deadLetters = [];
    private readonly Dictionary<string, string> _activeDedup = new(StringComparer.Ordinal);

    /// <summary>Creates an empty queue that reads leases and delays from <paramref name="time"/>.</summary>
    /// <param name="time">Clock for lease expiry, release delays, dead-letter times, and <see cref="PendingCount"/>.</param>
    /// <param name="name">Queue name exposed as <see cref="Name"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="time"/> or <paramref name="name"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty or white space.</exception>
    public InMemoryWorkQueue(TimeProvider time, string name)
    {
        ArgumentNullException.ThrowIfNull(time);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _time = time;
        Name = name;
    }

    /// <summary>Queue name passed to the constructor. <see cref="IQueuePendingSource"/> uses it as the <c>worker</c> metric tag.</summary>
    public string Name { get; }

    /// <summary>Items waiting to be claimed. Leased, completed, and quarantined items are not included.</summary>
    public long? PendingCount
    {
        get
        {
            lock (_gate)
            {
                var now = _time.GetUtcNow();
                return _items.Count(entry => entry.IsWaiting(now));
            }
        }
    }

    /// <summary>Items removed by <see cref="FailAsync"/>. The returned list is a copy taken under the queue lock.</summary>
    public IReadOnlyList<DeadLetter<T>> DeadLetters
    {
        get
        {
            lock (_gate)
            {
                return _deadLetters.ToArray();
            }
        }
    }

    /// <summary>Appends <paramref name="payload"/> and returns a new id. The item can be claimed immediately.</summary>
    /// <param name="payload">Body stored on the work item.</param>
    /// <param name="partitionKey">
    /// Optional ordering key. Null may run beside any other item.
    /// A non-null key is not leased while another item with that key is leased.
    /// </param>
    /// <returns>The new item id, an <c>n</c>-formatted GUID.</returns>
    public string Enqueue(T payload, string? partitionKey = null) =>
        EnqueueCore(payload, new WorkItemEnqueueOptions(PartitionKey: partitionKey));

    /// <inheritdoc />
    public Task<string> EnqueueAsync(
        T payload,
        WorkItemEnqueueOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(EnqueueCore(payload, options));
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> EnqueueBatchAsync(
        IReadOnlyList<(T Payload, WorkItemEnqueueOptions? Options)> items,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        cancellationToken.ThrowIfCancellationRequested();
        var ids = new string[items.Count];
        for (var index = 0; index < items.Count; index++)
        {
            ids[index] = EnqueueCore(items[index].Payload, items[index].Options);
        }

        return Task.FromResult<IReadOnlyList<string>>(ids);
    }

    /// <summary>
    /// Leases up to <paramref name="max"/> ready items for <paramref name="leaseDuration"/>, in enqueue order.
    /// An item is not ready while its lease is still in the future or its available time is still in the future.
    /// An item whose <see cref="WorkItem{T}.PartitionKey"/> is already leased, or already taken in this call, is skipped.
    /// Each returned item has its attempt incremented. The lease end is the current clock time plus <paramref name="leaseDuration"/>.
    /// </summary>
    /// <param name="max">Maximum number of items to lease. Must be at least 1.</param>
    /// <param name="leaseDuration">How long the lease lasts. Must be positive and must not overflow when added to the current time.</param>
    /// <param name="cancellationToken">Checked before the queue is locked. A cancelled token leases nothing.</param>
    /// <returns>The leased items. The list is empty when nothing is ready.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="max"/> is less than 1, <paramref name="leaseDuration"/> is zero or negative,
    /// or adding it to <see cref="TimeProvider.GetUtcNow"/> overflows.
    /// </exception>
    public Task<IReadOnlyList<WorkItem<T>>> ClaimAsync(int max, TimeSpan leaseDuration, CancellationToken cancellationToken)
    {
        if (max < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(max), "Claim max must be at least 1.");
        }

        if (leaseDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(leaseDuration), "Lease duration must be positive.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var now = _time.GetUtcNow();
        DateTimeOffset leaseUntil;
        try
        {
            leaseUntil = now + leaseDuration;
        }
        catch (ArgumentOutOfRangeException exception)
        {
            throw new ArgumentOutOfRangeException(nameof(leaseDuration), exception.Message);
        }

        lock (_gate)
        {
            var claimed = new List<WorkItem<T>>();
            var blockedKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in _items)
            {
                if (entry.IsLeased(now) && entry.PartitionKey is { } leasedKey)
                {
                    blockedKeys.Add(leasedKey);
                }
            }

            foreach (var entry in _items)
            {
                if (claimed.Count >= max)
                {
                    break;
                }

                if (!entry.IsReady(now))
                {
                    continue;
                }

                if (entry.PartitionKey is { } key && !blockedKeys.Add(key))
                {
                    continue;
                }

                entry.Attempt++;
                entry.LeaseId = "memory#" + Guid.NewGuid().ToString("n");
                entry.LeaseUntil = leaseUntil;
                entry.AvailableAt = DateTimeOffset.MinValue;
                claimed.Add(entry.ToItem());
            }

            return Task.FromResult<IReadOnlyList<WorkItem<T>>>(claimed);
        }
    }

    /// <summary>
    /// Removes a leased item. A later call for an id that was already completed returns without changing the queue.
    /// </summary>
    /// <param name="item">Item returned by <see cref="ClaimAsync"/>. Its lease and attempt must still match the queue entry.</param>
    /// <param name="cancellationToken">Checked before the queue is locked.</param>
    /// <returns>A completed task.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="item"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The id is not in the queue, the entry is quarantined, or the lease and attempt do not match <paramref name="item"/>.
    /// </exception>
    public Task CompleteAsync(WorkItem<T> item, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_completed.Contains(item.Id))
            {
                return Task.CompletedTask;
            }

            var entry = Find(item.Id) ?? throw Unknown(item.Id);
            EnsureCurrentLease(entry, item);
            entry.Completed = true;
            entry.LeaseUntil = null;
            _items.Remove(entry);
            _completed.Add(entry.Id);
            ForgetDedup(entry);
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Clears the lease and makes the item ready after <paramref name="delay"/>.
    /// Null, zero, and negative delays are ready at the current clock time.
    /// An id that was already completed returns without changing the queue.
    /// </summary>
    /// <param name="item">Item returned by <see cref="ClaimAsync"/>. Its lease and attempt must still match the queue entry.</param>
    /// <param name="delay">Wait from <see cref="TimeProvider.GetUtcNow"/> before the item can be claimed again. Null or a non-positive value means no extra wait.</param>
    /// <param name="cancellationToken">Checked before the queue is locked.</param>
    /// <returns>A completed task.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="item"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The id is not in the queue, the entry is quarantined, or the lease and attempt do not match <paramref name="item"/>.
    /// </exception>
    public Task ReleaseAsync(WorkItem<T> item, TimeSpan? delay, CancellationToken cancellationToken) =>
        ReleaseCore(item, delay, returnAttempt: false, cancellationToken);

    /// <inheritdoc />
    public Task ReturnUnprocessedAsync(WorkItem<T> item, TimeSpan? delay, CancellationToken cancellationToken) =>
        ReleaseCore(item, delay, returnAttempt: true, cancellationToken);

    /// <inheritdoc />
    public Task ReturnUnprocessedBatchAsync(IReadOnlyList<WorkItem<T>> items, TimeSpan? delay, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        for (var i = 0; i < items.Count; i++)
        {
            ReturnUnprocessedAsync(items[i], delay, cancellationToken).GetAwaiter().GetResult();
        }

        return Task.CompletedTask;
    }

    private Task ReleaseCore(WorkItem<T> item, TimeSpan? delay, bool returnAttempt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        cancellationToken.ThrowIfCancellationRequested();
        var wait = delay is { } value && value > TimeSpan.Zero ? value : TimeSpan.Zero;
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            if (_completed.Contains(item.Id))
            {
                return Task.CompletedTask;
            }

            var entry = Find(item.Id) ?? throw Unknown(item.Id);
            EnsureCurrentLease(entry, item);
            if (returnAttempt && entry.Attempt > 0)
            {
                entry.Attempt--;
            }

            entry.LeaseId = null;
            entry.LeaseUntil = null;
            entry.AvailableAt = now + wait;
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Removes the item and appends a <see cref="DeadLetter{T}"/> stamped with the current clock time.
    /// A later call for an id that was already quarantined returns without changing the queue.
    /// </summary>
    /// <param name="item">Item returned by <see cref="ClaimAsync"/>. Its lease and attempt must still match the queue entry.</param>
    /// <param name="reason">Stored on the dead letter. It cannot be empty.</param>
    /// <param name="cancellationToken">Checked before the queue is locked.</param>
    /// <returns>A completed task.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="item"/> or <paramref name="reason"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="reason"/> is empty or white space.</exception>
    /// <exception cref="InvalidOperationException">
    /// The id is not in the queue, the entry is quarantined, or the lease and attempt do not match <paramref name="item"/>.
    /// </exception>
    public Task FailAsync(WorkItem<T> item, string reason, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        cancellationToken.ThrowIfCancellationRequested();
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            if (_quarantined.Contains(item.Id))
            {
                return Task.CompletedTask;
            }

            var entry = Find(item.Id) ?? throw Unknown(item.Id);
            EnsureCurrentLease(entry, item);
            entry.Quarantined = true;
            entry.LeaseUntil = null;
            _items.Remove(entry);
            _quarantined.Add(entry.Id);
            ForgetDedup(entry);
            _deadLetters.Add(new DeadLetter<T>(entry.Id, entry.Payload, entry.Attempt, entry.PartitionKey, reason, now));
            return Task.CompletedTask;
        }
    }

    /// <inheritdoc />
    public bool SupportsLeaseRenewal => true;

    /// <inheritdoc />
    public Task<DateTimeOffset?> RenewLeaseAsync(WorkItem<T> item, TimeSpan leaseDuration, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (leaseDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(leaseDuration), "Lease duration must be positive.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var now = _time.GetUtcNow();
        DateTimeOffset leaseUntil;
        try
        {
            leaseUntil = now + leaseDuration;
        }
        catch (ArgumentOutOfRangeException exception)
        {
            throw new ArgumentOutOfRangeException(nameof(leaseDuration), exception.Message);
        }

        lock (_gate)
        {
            var entry = Find(item.Id);
            if (entry is null || entry.LeaseUntil != item.LeaseUntil || !LeaseIdMatches(entry, item) || !entry.IsLeased(now))
            {
                return Task.FromResult<DateTimeOffset?>(null);
            }

            entry.LeaseUntil = leaseUntil;
            return Task.FromResult<DateTimeOffset?>(leaseUntil);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<string, DateTimeOffset>> RenewLeaseBatchAsync(
        IReadOnlyList<WorkItem<T>> items,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (leaseDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(leaseDuration), "Lease duration must be positive.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (items.Count == 0)
        {
            return Task.FromResult<IReadOnlyDictionary<string, DateTimeOffset>>(
                new Dictionary<string, DateTimeOffset>(0, StringComparer.Ordinal));
        }

        var now = _time.GetUtcNow();
        DateTimeOffset leaseUntil;
        try
        {
            leaseUntil = now + leaseDuration;
        }
        catch (ArgumentOutOfRangeException exception)
        {
            throw new ArgumentOutOfRangeException(nameof(leaseDuration), exception.Message);
        }

        var renewed = new Dictionary<string, DateTimeOffset>(items.Count, StringComparer.Ordinal);
        lock (_gate)
        {
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i] ?? throw new ArgumentException("Batch items must not contain null.", nameof(items));
                var entry = Find(item.Id);
                if (entry is null || entry.LeaseUntil != item.LeaseUntil || !LeaseIdMatches(entry, item) || !entry.IsLeased(now))
                {
                    continue;
                }

                entry.LeaseUntil = leaseUntil;
                renewed[item.Id] = leaseUntil;
            }
        }

        return Task.FromResult<IReadOnlyDictionary<string, DateTimeOffset>>(renewed);
    }

    /// <summary>Returns <see cref="PendingCount"/>.</summary>
    /// <param name="cancellationToken">Checked before the count is read.</param>
    /// <returns>The same value as <see cref="PendingCount"/>: items that are not currently leased. Completed and quarantined items are already removed.</returns>
    public Task<long?> GetPendingCountAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(PendingCount);
    }

    private string EnqueueCore(T payload, WorkItemEnqueueOptions? options)
    {
        var partitionKey = options?.PartitionKey;
        var dedup = string.IsNullOrWhiteSpace(options?.DeduplicationKey) ? null : options!.DeduplicationKey.Trim();
        var headers = CopyHeaders(options?.Headers);
        var now = _time.GetUtcNow();
        var delay = options?.Delay is { } wait && wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        lock (_gate)
        {
            if (dedup is not null && _activeDedup.TryGetValue(dedup, out var existing))
            {
                return existing;
            }

            var id = Guid.NewGuid().ToString("n");
            var entry = new Entry(id, payload, partitionKey, headers, dedup)
            {
                AvailableAt = delay > TimeSpan.Zero ? now + delay : DateTimeOffset.MinValue,
            };
            _items.Add(entry);
            if (dedup is not null)
            {
                _activeDedup[dedup] = id;
            }

            return id;
        }
    }

    private void ForgetDedup(Entry entry)
    {
        if (entry.DeduplicationKey is { } key
            && _activeDedup.TryGetValue(key, out var id)
            && id == entry.Id)
        {
            _activeDedup.Remove(key);
        }
    }

    private static IReadOnlyDictionary<string, string>? CopyHeaders(IReadOnlyDictionary<string, string>? headers)
    {
        if (headers is null || headers.Count == 0)
        {
            return null;
        }

        return new Dictionary<string, string>(headers, StringComparer.Ordinal);
    }

    private Entry? Find(string id)
    {
        foreach (var entry in _items)
        {
            if (entry.Id == id)
            {
                return entry;
            }
        }

        return null;
    }

    private static void EnsureCurrentLease(Entry entry, WorkItem<T> item)
    {
        if (entry.Quarantined)
        {
            throw new InvalidOperationException($"Work item '{item.Id}' is quarantined.");
        }

        if (!LeaseMatches(entry, item))
        {
            throw new InvalidOperationException($"Work item '{item.Id}' lease is no longer current.");
        }
    }

    /// <summary>
    /// Complete, release, and fail match the lease id of this claim and the attempt.
    /// An item without <see cref="WorkItem{T}.LeaseId"/> is stale, because it cannot identify its claim.
    /// </summary>
    private static bool LeaseIdMatches(Entry entry, WorkItem<T> item) =>
        item.LeaseId is not null
        && string.Equals(entry.LeaseId, item.LeaseId, StringComparison.Ordinal);

    private static bool LeaseMatches(Entry entry, WorkItem<T> item) =>
        item.LeaseId is not null
        && string.Equals(entry.LeaseId, item.LeaseId, StringComparison.Ordinal)
        && entry.Attempt == item.Attempt;

    private static InvalidOperationException Unknown(string id) =>
        new($"Work item '{id}' is not in the queue.");

    private sealed class Entry(
        string id,
        T payload,
        string? partitionKey,
        IReadOnlyDictionary<string, string>? headers,
        string? deduplicationKey)
    {
        public string Id { get; } = id;

        public T Payload { get; } = payload;

        public string? PartitionKey { get; } = partitionKey;

        public IReadOnlyDictionary<string, string>? Headers { get; } = headers;

        public string? DeduplicationKey { get; } = deduplicationKey;

        public int Attempt { get; set; }

        public string? LeaseId { get; set; }

        public DateTimeOffset? LeaseUntil { get; set; }

        public DateTimeOffset AvailableAt { get; set; } = DateTimeOffset.MinValue;

        public bool Completed { get; set; }

        public bool Quarantined { get; set; }

        public bool IsLeased(DateTimeOffset now) =>
            LeaseUntil is { } until && until > now;

        public bool IsReady(DateTimeOffset now) =>
            !IsLeased(now) && AvailableAt <= now;

        public bool IsWaiting(DateTimeOffset now) =>
            !IsLeased(now);

        public WorkItem<T> ToItem() =>
            new WorkItem<T>(Id, Payload, Attempt, LeaseUntil ?? DateTimeOffset.MinValue, PartitionKey, Headers) { LeaseId = LeaseId };
    }
}
