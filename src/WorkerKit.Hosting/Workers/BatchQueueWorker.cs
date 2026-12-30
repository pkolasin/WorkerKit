using System.Runtime.CompilerServices;
using WorkerKit.Abstractions.Options;
using WorkerKit.Abstractions.Queues;
using WorkerKit.Abstractions.Workers;
using WorkerKit.Hosting.Pipeline;

namespace WorkerKit.Hosting.Workers;

internal static class BatchQueueConsumerRegistry
{
    private static readonly ConditionalWeakTable<object, ConsumerSlot> Slots = new();

    public static void Acquire(object queue, string queueName, object owner, string ownerName)
    {
        var slot = Slots.GetOrCreateValue(queue);
        lock (slot)
        {
            if (slot.Owner is null || ReferenceEquals(slot.Owner, owner))
            {
                slot.Owner = owner;
                slot.OwnerName = ownerName;
                return;
            }

            throw new InvalidOperationException(
                $"Queue '{queueName}' is already attached to BatchQueueWorker '{slot.OwnerName}'. " +
                "IBatchMessageQueue<T> supports only a single consumer to preserve strict FIFO ordering and partial acknowledgment. " +
                "Use MessageRouter<T> with a separate BoundedMemoryQueue<T> per consumer for fan-out, or use IWorkQueue<T> (InMemoryWorkQueue<T> / SqlWorkQueue<T>) for competing consumers.");
        }
    }

    public static void Release(object queue, object owner)
    {
        if (!Slots.TryGetValue(queue, out var slot))
        {
            return;
        }

        lock (slot)
        {
            if (ReferenceEquals(slot.Owner, owner))
            {
                slot.Owner = null;
                slot.OwnerName = null;
            }
        }
    }

    private sealed class ConsumerSlot
    {
        public object? Owner;
        public string? OwnerName;
    }
}

/// <summary>
/// Batch-oriented queue consumer built on <see cref="PeriodicWorker"/> (<see cref="WorkerBase"/>) that processes claimed
/// or pinned batches via <see cref="ProcessBatchAsync"/> over either <see cref="IWorkQueue{T}"/> or <see cref="IBatchMessageQueue{T}"/>.
/// </summary>
/// <typeparam name="T">Payload type carried by the queue.</typeparam>
/// <remarks>
/// <para>
/// Unlike <see cref="QueueWorker{T}"/> (which dispatches items one-by-one through <see cref="IWorkItemHandler{T}"/>),
/// <see cref="BatchQueueWorker{T}"/> delivers the entire claimed/pinned batch to <see cref="ProcessBatchAsync"/> via
/// <see cref="QueueBatchContext{T}"/> so subclasses can perform bulk writes, framed protocol sends, or prefix partial acknowledgments.
/// </para>
/// <para>
/// Default settlement rules:
/// <list type="bullet">
/// <item><description>After <see cref="ProcessBatchAsync"/> returns normally, any untouched items (<see cref="QueueBatchContext{T}.RemainingCount"/> &gt; 0) are automatically completed.</description></item>
/// <item><description>After an exception, remaining items are retried or quarantined/dead-lettered using <see cref="QueueWorkerOptions.MaxAttempts"/> and <see cref="QueueWorkerOptions.RetryDelay"/> (or immediately quarantined/dead-lettered on <see cref="PermanentWorkItemException"/>).</description></item>
/// <item><description>On cancellation, remaining items are released back to the queue without delay.</description></item>
/// </list>
/// </para>
/// </remarks>
public abstract class BatchQueueWorker<T> : PeriodicWorker, IQueueBatches
{
    private readonly IWorkQueue<T>? _workQueue;
    private readonly IBatchMessageQueue<T>? _batchQueue;
    private readonly QueueIdleTracker _idleTracker = new();
    private readonly AsyncLocal<bool> _directBatchCall = new();
    private TimeSpan? _idle;
    private TimeSpan? _nextBatchDelay;
    private int _consecutiveBatchFailures;
    private int _warnedAutoRenewIgnored;

    /// <summary>Creates a batch queue worker backed by <see cref="IWorkQueue{T}"/> (supports competing consumers).</summary>
    /// <param name="context">Shared worker infrastructure services.</param>
    /// <param name="queue">Work queue to claim batches from.</param>
    /// <param name="options">Named <see cref="QueueWorkerOptions"/> monitor keyed by <see cref="WorkerBase.WorkerName"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="context"/>, <paramref name="queue"/>, or <paramref name="options"/> is null.</exception>
    protected BatchQueueWorker(
        WorkerContext context,
        IWorkQueue<T> queue,
        IOptionsMonitor<QueueWorkerOptions> options)
        : base(context)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(options);
        _workQueue = queue;
        Options = options;
    }

    /// <summary>Creates a batch queue worker backed by <see cref="IBatchMessageQueue{T}"/> (single-consumer strict FIFO).</summary>
    /// <param name="context">Shared worker infrastructure services.</param>
    /// <param name="queue">Bounded batch message queue to peek batches from.</param>
    /// <param name="options">Named <see cref="QueueWorkerOptions"/> monitor keyed by <see cref="WorkerBase.WorkerName"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="context"/>, <paramref name="queue"/>, or <paramref name="options"/> is null.</exception>
    protected BatchQueueWorker(
        WorkerContext context,
        IBatchMessageQueue<T> queue,
        IOptionsMonitor<QueueWorkerOptions> options)
        : base(context)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(options);
        _batchQueue = queue;
        Options = options;
    }

    /// <summary>Named <see cref="QueueWorkerOptions"/> monitor passed to the constructor.</summary>
    protected IOptionsMonitor<QueueWorkerOptions> Options { get; }

    internal override WorkerKind StatusKind => WorkerKind.Queue;

    /// <summary>
    /// Delay until the next claim on <see cref="IWorkQueue{T}"/> (and heartbeat grace registration interval for both queue models).
    /// Capped by <see cref="QueueWorkerOptions.IdleTimeout"/> when set.
    /// </summary>
    protected override TimeSpan Interval
    {
        get
        {
            var options = Options.Get(WorkerName);
            if (_idle is not { } current)
            {
                return options.MaxIdleDelay;
            }

            return _idleTracker.CapDelay(current, Context.Time.GetUtcNow(), options);
        }
    }

    private protected override TimeSpan? PostIterationDelayOverride =>
        _batchQueue is not null ? _nextBatchDelay : null;

    /// <summary><see cref="QueueWorkerOptions.Enabled"/> for this worker (or the configured instance <c>Enabled</c> override when hosted via <see cref="ConfiguredWorkerHost"/>).</summary>
    protected override bool IsEnabled => ConfiguredEnabled ?? Options.Get(WorkerName).Enabled;

    /// <inheritdoc />
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        if (IsEnabled)
        {
            var options = Options.Get(WorkerName);
            if (_batchQueue is not null)
            {
                BatchQueueConsumerRegistry.Acquire(_batchQueue, _batchQueue.Name, this, WorkerName);
                if (options.AutoRenewLease)
                {
                    WarnAutoRenewIgnoredOnBatchQueue();
                }
            }
            else if (_workQueue is not null && options.AutoRenewLease)
            {
                QueueLeaseRenewal.EnsureSupported(_workQueue, WorkerName);
            }
        }

        return base.StartAsync(cancellationToken);
    }

    /// <inheritdoc />
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await base.StopAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (_batchQueue is not null)
            {
                BatchQueueConsumerRegistry.Release(_batchQueue, this);
            }
        }
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        if (_batchQueue is not null)
        {
            BatchQueueConsumerRegistry.Release(_batchQueue, this);
        }

        base.Dispose();
    }

    /// <summary>
    /// Processes one claimed or pinned batch. Any items still unhandled (<see cref="QueueBatchContext{T}.RemainingCount"/> &gt; 0)
    /// when this method returns normally are automatically completed.
    /// </summary>
    /// <param name="batch">Batch handle providing payloads, optional <see cref="QueueBatchContext{T}.WorkItems"/>, and settlement operations.</param>
    /// <param name="cancellationToken">Cancels batch processing.</param>
    /// <returns>A task representing the batch work.</returns>
    protected abstract Task ProcessBatchAsync(QueueBatchContext<T> batch, CancellationToken cancellationToken);

    /// <summary>
    /// Called when the queue has been empty for at least <see cref="QueueWorkerOptions.IdleTimeout"/>.
    /// Frequency is controlled by <see cref="QueueWorkerOptions.IdleMode"/>.
    /// Throwing from this hook fails the iteration (degrading worker status) so subclasses may surface or recover from dead connections.
    /// </summary>
    /// <param name="idleFor">Elapsed time since the current idle period started.</param>
    /// <param name="cancellationToken">Cancels the idle action.</param>
    /// <returns>A task representing the idle action.</returns>
    protected virtual Task OnIdleAsync(TimeSpan idleFor, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// Runs one batch pass directly (ignoring <see cref="WorkerBase.IsEnabled"/> and without sleeping).
    /// When backed by <see cref="IBatchMessageQueue{T}"/>, peeks non-blockingly (<see cref="TimeSpan.Zero"/> wait) so empty queues return immediately.
    /// </summary>
    /// <param name="cancellationToken">Cancels the batch pass.</param>
    /// <returns>The iteration result for this pass.</returns>
    public async Task<WorkerIterationResult> RunBatchAsync(CancellationToken cancellationToken = default)
    {
        var previous = _directBatchCall.Value;
        _directBatchCall.Value = true;
        try
        {
            return await RunIterationAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _directBatchCall.Value = previous;
        }
    }

    /// <inheritdoc />
    protected override async Task ExecuteWorkerAsync(CancellationToken cancellationToken)
    {
        if (_batchQueue is not null)
        {
            BatchQueueConsumerRegistry.Acquire(_batchQueue, _batchQueue.Name, this, WorkerName);
        }

        Logger.LogInformation("Batch queue worker {Worker} started", WorkerName);
        try
        {
            await base.ExecuteWorkerAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Logger.LogInformation("Batch queue worker {Worker} stopped", WorkerName);
        }
    }

    /// <inheritdoc />
    protected override void LogDisabled()
    {
        Logger.LogInformation("Batch queue worker {Worker} is disabled", WorkerName);
    }

    private protected override void OnBeforeWorkerRun(bool isRestartOrStart)
    {
        base.OnBeforeWorkerRun(isRestartOrStart);
        _idleTracker.Reset();
        _nextBatchDelay = null;
    }

    private protected override void OnBeforeResumedHook()
    {
        base.OnBeforeResumedHook();
        _idleTracker.Reset();
    }

    /// <inheritdoc />
    protected sealed override Task<int> RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        _ = services;
        return _batchQueue is not null
            ? RunBatchQueueOnceAsync(cancellationToken)
            : RunWorkQueueOnceAsync(cancellationToken);
    }

    private async Task<int> RunWorkQueueOnceAsync(CancellationToken cancellationToken)
    {
        var options = Options.Get(WorkerName);
        if (options.AutoRenewLease)
        {
            QueueLeaseRenewal.EnsureSupported(_workQueue!, WorkerName);
        }

        var claimTimestamp = Context.Time.GetTimestamp();
        var items = await _workQueue!.ClaimAsync(options.BatchSize, options.LeaseDuration, cancellationToken)
            .ConfigureAwait(false);

        items = await QuarantineOverLimitAsync(items, options).ConfigureAwait(false);

        if (items.Count == 0)
        {
            NoteIdle(options, empty: true);
            if (_idleTracker.TryCheckIdle(Context.Time.GetUtcNow(), options, out var idleFor))
            {
                await OnIdleAsync(idleFor, cancellationToken).ConfigureAwait(false);
            }

            return 0;
        }

        _idleTracker.RecordActivity();
        if (!options.AutoRenewLease)
        {
            return await RunWorkQueueBatchDirectAsync(items, options, cancellationToken).ConfigureAwait(false);
        }

        return await RunWorkQueueBatchWithRenewalAsync(items, options, claimTimestamp, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<WorkItem<T>>> QuarantineOverLimitAsync(
        IReadOnlyList<WorkItem<T>> items,
        QueueWorkerOptions options)
    {
        List<WorkItem<T>>? runnable = null;
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.Attempt > options.MaxAttempts)
            {
                var reason = $"Attempt {item.Attempt} exceeds MaxAttempts ({options.MaxAttempts}); quarantined without running the handler.";
                Logger.LogError(
                    "Item {Id} exceeded MaxAttempts (attempt {Attempt} > {MaxAttempts}); quarantined without running the handler",
                    item.Id,
                    item.Attempt,
                    options.MaxAttempts);
                await _workQueue!.FailAsync(item, reason, CancellationToken.None).ConfigureAwait(false);
                runnable ??= new List<WorkItem<T>>(items.Take(i));
                continue;
            }

            runnable?.Add(item);
        }

        return runnable ?? items;
    }

    private async Task<int> RunWorkQueueBatchDirectAsync(
        IReadOnlyList<WorkItem<T>> items,
        QueueWorkerOptions options,
        CancellationToken cancellationToken)
    {
        var batch = new QueueBatchContext<T>(_workQueue!, items);
        try
        {
            await ProcessBatchAsync(batch, cancellationToken).ConfigureAwait(false);
            await batch.CompleteRemainingAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await batch.ReleaseRemainingOnCancelAsync().ConfigureAwait(false);
            throw;
        }
        catch (Exception exception)
        {
            await batch.FailOrRetryRemainingAsync(
                exception,
                options,
                _consecutiveBatchFailures,
                value => _consecutiveBatchFailures = value).ConfigureAwait(false);
            NoteIdle(options, empty: false);
            throw;
        }

        if (batch.HasReleasedItems)
        {
            _idle = batch.RequestedReleaseDelay is { } delay && delay > TimeSpan.Zero
                ? delay
                : options.MinIdleDelay;
        }
        else
        {
            NoteIdle(options, empty: false);
        }

        return batch.CompletedCount;
    }

    private async Task<int> RunWorkQueueBatchWithRenewalAsync(
        IReadOnlyList<WorkItem<T>> items,
        QueueWorkerOptions options,
        long claimTimestamp,
        CancellationToken cancellationToken)
    {
        QueueLeaseRenewal.TouchHeartbeat(Context.Heartbeat, WorkerName);

        using var batchCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var renewalStopCts = new CancellationTokenSource();
        var batch = new QueueBatchContext<T>(_workQueue!, items, batchCts.Token);
        var renewalState = new BatchRenewalState();
        var renewalTask = RunBatchRenewalLoopAsync(
            batch,
            options,
            claimTimestamp,
            batchCts,
            renewalState,
            renewalStopCts.Token);

        Exception? handlerException = null;
        try
        {
            await ProcessBatchAsync(batch, batchCts.Token).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            handlerException = exception;
        }
        finally
        {
            await renewalStopCts.CancelAsync().ConfigureAwait(false);
            await renewalTask.ConfigureAwait(false);
        }

        if (batch.IsLeaseLost)
        {
            await batch.ReleaseStillHeldOnLeaseLostAsync().ConfigureAwait(false);
            NoteIdle(options, empty: false);
            return batch.CompletedCount;
        }

        if (renewalState.CapReached && !cancellationToken.IsCancellationRequested)
        {
            var capException = new TimeoutException(
                $"Batch processing in worker '{WorkerName}' exceeded MaxRenewalDuration ({options.MaxRenewalDuration}).");
            await batch.FailOrRetryRemainingAsync(
                capException,
                options,
                _consecutiveBatchFailures,
                value => _consecutiveBatchFailures = value).ConfigureAwait(false);
            NoteIdle(options, empty: false);
            throw capException;
        }

        if (handlerException is OperationCanceledException && cancellationToken.IsCancellationRequested)
        {
            await batch.ReleaseRemainingOnCancelAsync().ConfigureAwait(false);
            throw handlerException;
        }

        if (handlerException is not null)
        {
            await batch.FailOrRetryRemainingAsync(
                handlerException,
                options,
                _consecutiveBatchFailures,
                value => _consecutiveBatchFailures = value).ConfigureAwait(false);
            NoteIdle(options, empty: false);
            throw handlerException;
        }

        await batch.CompleteRemainingAsync(cancellationToken).ConfigureAwait(false);

        if (batch.HasReleasedItems)
        {
            _idle = batch.RequestedReleaseDelay is { } delay && delay > TimeSpan.Zero
                ? delay
                : options.MinIdleDelay;
        }
        else
        {
            NoteIdle(options, empty: false);
        }

        return batch.CompletedCount;
    }

    private async Task RunBatchRenewalLoopAsync(
        QueueBatchContext<T> batch,
        QueueWorkerOptions options,
        long claimTimestamp,
        CancellationTokenSource batchCts,
        BatchRenewalState state,
        CancellationToken renewalStopToken)
    {
        var renewalInterval = QueueLeaseRenewal.RenewalInterval(options.LeaseDuration);
        var nextWait = renewalInterval;
        var leaseStartTimestamp = claimTimestamp;
        var consecutiveErrors = 0;

        while (!renewalStopToken.IsCancellationRequested)
        {
            var elapsed = Context.Time.GetElapsedTime(claimTimestamp);
            var timeUntilCap = options.MaxRenewalDuration - elapsed;
            if (timeUntilCap <= TimeSpan.Zero)
            {
                state.CapReached = true;
                CancelSafely(batchCts);
                return;
            }

            var delay = nextWait < timeUntilCap ? nextWait : timeUntilCap;
            try
            {
                await Context.Time.Delay(delay, renewalStopToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (renewalStopToken.IsCancellationRequested)
            {
                return;
            }

            elapsed = Context.Time.GetElapsedTime(claimTimestamp);
            if (elapsed >= options.MaxRenewalDuration)
            {
                state.CapReached = true;
                CancelSafely(batchCts);
                return;
            }

            var callStartTimestamp = Context.Time.GetTimestamp();
            try
            {
                var outcome = await batch.RenewRemainingAsync(options.LeaseDuration, renewalStopToken)
                    .ConfigureAwait(false);
                if (!outcome.HasRemaining)
                {
                    return;
                }

                consecutiveErrors = 0;
                nextWait = renewalInterval;
                if (outcome.LostItems.Length > 0)
                {
                    RecordBatchLeaseLost(outcome.LostItems);
                    CancelSafely(batchCts);
                    return;
                }

                if (outcome.RenewedCount > 0)
                {
                    leaseStartTimestamp = callStartTimestamp;
                    QueueLeaseRenewal.TouchHeartbeat(Context.Heartbeat, WorkerName);
                }
            }
            catch (OperationCanceledException) when (renewalStopToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                consecutiveErrors++;
                Logger.LogWarning(
                    exception,
                    "Transient error renewing leases for batch queue worker {Worker}; retrying until known lease expiry",
                    WorkerName);

                var remainingLease = options.LeaseDuration - Context.Time.GetElapsedTime(leaseStartTimestamp);
                if (remainingLease <= TimeSpan.Zero)
                {
                    var lostItems = await batch.MarkAllRemainingLeaseLostAsync().ConfigureAwait(false);
                    RecordBatchLeaseLost(lostItems);
                    CancelSafely(batchCts);
                    return;
                }

                var remainingCap = options.MaxRenewalDuration - Context.Time.GetElapsedTime(claimTimestamp);
                if (remainingCap <= TimeSpan.Zero)
                {
                    state.CapReached = true;
                    CancelSafely(batchCts);
                    return;
                }

                nextWait = QueueLeaseRenewal.RetryDelay(renewalInterval, remainingLease, remainingCap, consecutiveErrors);
            }
        }
    }

    private void RecordBatchLeaseLost(WorkItem<T>[] lostItems)
    {
        for (var i = 0; i < lostItems.Length; i++)
        {
            var item = lostItems[i];
            Logger.LogWarning(
                "Lease lost for item {Id} (attempt {Attempt}) in batch queue worker {Worker}; cancelling batch",
                item.Id,
                item.Attempt,
                WorkerName);
            Context.Telemetry?.RecordItem(WorkerName, QueueLeaseRenewal.LeaseLostOutcome);
        }
    }

    private void WarnAutoRenewIgnoredOnBatchQueue()
    {
        if (Interlocked.Exchange(ref _warnedAutoRenewIgnored, 1) == 0)
        {
            Logger.LogWarning(
                "AutoRenewLease is enabled for batch queue worker {Worker}, but IBatchMessageQueue<T> does not use leases; automatic lease renewal will be ignored",
                WorkerName);
        }
    }

    private static void CancelSafely(CancellationTokenSource cts)
    {
        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private sealed class BatchRenewalState
    {
        public volatile bool CapReached;
    }

    private async Task<int> RunBatchQueueOnceAsync(CancellationToken cancellationToken)
    {
        var options = Options.Get(WorkerName);
        if (options.AutoRenewLease)
        {
            WarnAutoRenewIgnoredOnBatchQueue();
        }
        var now = Context.Time.GetUtcNow();
        var peekWait = _directBatchCall.Value
            ? TimeSpan.Zero
            : _idleTracker.CapDelay(options.MaxIdleDelay, now, options);

        var (completed, msgBatch) = await RunInterruptibleForPauseAsync(
            ct => _batchQueue!.PeekBatchAsync(options.BatchSize, peekWait, ct).AsTask(),
            cancellationToken).ConfigureAwait(false);

        if (!completed || msgBatch is null)
        {
            _nextBatchDelay = TimeSpan.Zero;
            return 0;
        }

        if (msgBatch.Items.Count == 0)
        {
            var afterPeek = Context.Time.GetUtcNow();
            _nextBatchDelay = msgBatch.IsCompleted
                ? _idleTracker.CapDelay(options.MaxIdleDelay, afterPeek, options)
                : TimeSpan.Zero;

            if (_idleTracker.TryCheckIdle(afterPeek, options, out var idleFor))
            {
                await OnIdleAsync(idleFor, cancellationToken).ConfigureAwait(false);
            }

            return 0;
        }

        _idleTracker.RecordActivity();
        var batch = new QueueBatchContext<T>(_batchQueue!, msgBatch);
        try
        {
            await ProcessBatchAsync(batch, cancellationToken).ConfigureAwait(false);
            await batch.CompleteRemainingAsync(cancellationToken).ConfigureAwait(false);
            if (batch.HasAcknowledgedOrDeadLettered)
            {
                _consecutiveBatchFailures = 0;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await batch.ReleaseRemainingOnCancelAsync().ConfigureAwait(false);
            throw;
        }
        catch (Exception exception)
        {
            if (batch.HasAcknowledgedOrDeadLettered)
            {
                _consecutiveBatchFailures = 0;
            }

            await batch.FailOrRetryRemainingAsync(
                exception,
                options,
                _consecutiveBatchFailures,
                value => _consecutiveBatchFailures = value).ConfigureAwait(false);

            _nextBatchDelay = batch.RequestedReleaseDelay is { } retryDelay && retryDelay > TimeSpan.Zero
                ? retryDelay
                : (options.RetryDelay > TimeSpan.Zero ? options.RetryDelay : options.MinIdleDelay);
            throw;
        }

        _nextBatchDelay = batch.HasReleasedItems
            ? (batch.RequestedReleaseDelay is { } delay && delay > TimeSpan.Zero ? delay : options.MinIdleDelay)
            : TimeSpan.Zero;

        return batch.CompletedCount;
    }

    private void NoteIdle(QueueWorkerOptions options, bool empty)
    {
        if (!empty)
        {
            _idle = options.MinIdleDelay;
            return;
        }

        var current = _idle ?? options.MinIdleDelay;
        TimeSpan grown;
        try
        {
            grown = current > options.MaxIdleDelay / 2 ? options.MaxIdleDelay : current * 2;
        }
        catch (OverflowException)
        {
            grown = options.MaxIdleDelay;
        }

        _idle = grown > options.MaxIdleDelay ? options.MaxIdleDelay : grown;
    }
}
