using System.Diagnostics;
using WorkerKit.Hosting.Telemetry;

using WorkerKit.Abstractions.Options;
using WorkerKit.Abstractions.Queues;
using WorkerKit.Abstractions.Workers;
namespace WorkerKit.Hosting.Workers;

/// <summary>
/// Claims batches from <see cref="IWorkQueue{T}"/> and runs <see cref="IWorkItemHandler{T}"/> per item.
/// Built on <see cref="PeriodicWorker"/>, so an empty queue is a successful heartbeat and a failed claim degrades readiness.
/// Each item gets its own scope and, when <c>run</c> enabled telemetry, a child span of the iteration span.
/// </summary>
/// <typeparam name="T">Payload claimed from the queue and passed to <see cref="IWorkItemHandler{T}"/>.</typeparam>
/// <remarks>
/// <see cref="IsEnabled"/> reads <see cref="QueueWorkerOptions.Enabled"/>, which defaults to false.
/// When that flag is false the hosted loop logs once and does not register a heartbeat.
/// <see cref="RunBatchAsync"/> ignores the flag. An empty claim is still a successful heartbeat.
/// The delay between batches uses <see cref="WorkerContext.Time"/>.
/// <see cref="WorkerKit.Abstractions.Workers.IWorkerIterationObserver"/> records the iteration when the host registered one.
/// <see cref="NoOpWorkerIterationObserver"/> does nothing.
/// Register the hosted service with <see cref="WorkerKit.Hosting.DependencyInjection.QueueServiceCollectionExtensions.AddQueueWorker{TWorker,TPayload,THandler}(IServiceCollection, IConfiguration, string)"/>.
/// </remarks>
/// <example>
/// <code>
/// public sealed class BillingWorker : QueueWorker&lt;Invoice&gt;
/// {
///     public BillingWorker(
///         WorkerContext context,
///         IWorkQueue&lt;Invoice&gt; queue,
///         IOptionsMonitor&lt;QueueWorkerOptions&gt; options)
///         : base(context, queue, options)
///     {
///     }
///
///     protected override string WorkerName => "billing";
/// }
///
/// services.AddQueueWorker&lt;BillingWorker, Invoice, InvoiceHandler&gt;(configuration, "billing");
/// </code>
/// </example>
public abstract class QueueWorker<T> : PeriodicWorker, IQueueBatches
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IWorkQueue<T> _queue;
    private readonly WorkerTelemetry? _telemetry;
    private readonly QueueIdleTracker _idleTracker = new();
    private TimeSpan? _idle;

    /// <summary>Stores the queue and the named options monitor, then passes <paramref name="context"/> to <see cref="PeriodicWorker"/>.</summary>
    /// <param name="context">Scopes, heartbeat, observer, logger factory, telemetry, and clock.</param>
    /// <param name="queue">Queue this worker claims.</param>
    /// <param name="options">Named <see cref="QueueWorkerOptions"/>. The name read later is <see cref="WorkerBase.WorkerName"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="context"/>, <paramref name="queue"/>, or <paramref name="options"/> is null.</exception>
    protected QueueWorker(
        WorkerContext context,
        IWorkQueue<T> queue,
        IOptionsMonitor<QueueWorkerOptions> options)
        : base(context)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(options);
        _scopes = context.Scopes;
        _queue = queue;
        Options = options;
        _telemetry = context.Telemetry;
    }

    /// <summary>Named <see cref="QueueWorkerOptions"/> monitor passed to the constructor.</summary>
    protected IOptionsMonitor<QueueWorkerOptions> Options { get; }

    internal override WorkerKind StatusKind => WorkerKind.Queue;

    /// <summary>
    /// Delay until the next claim. Empty batches back off from <see cref="QueueWorkerOptions.MinIdleDelay"/>
    /// up to <see cref="QueueWorkerOptions.MaxIdleDelay"/>. The first read is the max, so the heartbeat grace
    /// covers the longest idle sleep. <see cref="RunOnceAsync"/> then shrinks it when the queue has work.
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

    /// <summary><see cref="QueueWorkerOptions.Enabled"/> for this worker (or the configured instance <c>Enabled</c> override when hosted via <see cref="ConfiguredWorkerHost"/>). The hosted loop stops when it is false.</summary>
    /// <remarks>
    /// The options property defaults to <see langword="false"/>.
    /// A false value logs once and does not register a heartbeat.
    /// <see cref="RunBatchAsync"/> and <see cref="PeriodicWorker.RunIterationAsync"/> ignore it.
    /// </remarks>
    protected override bool IsEnabled => ConfiguredEnabled ?? Options.Get(WorkerName).Enabled;

    /// <inheritdoc />
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        if (IsEnabled && Options.Get(WorkerName).AutoRenewLease)
        {
            QueueLeaseRenewal.EnsureSupported(_queue, WorkerName);
        }

        return base.StartAsync(cancellationToken);
    }

    /// <summary>
    /// Logs that this queue worker started, runs <see cref="PeriodicWorker.ExecuteWorkerAsync"/>, and logs that it stopped when the loop ends.
    /// </summary>
    /// <param name="cancellationToken">Passed to <see cref="PeriodicWorker.ExecuteWorkerAsync"/>.</param>
    /// <returns>A task that completes when the periodic loop stops.</returns>
    /// <exception cref="InvalidOperationException">The idle interval is zero or negative when the heartbeat is first registered.</exception>
    protected override async Task ExecuteWorkerAsync(CancellationToken cancellationToken)
    {
        Logger.LogInformation("Queue worker {Worker} started", WorkerName);
        try
        {
            await base.ExecuteWorkerAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Logger.LogInformation("Queue worker {Worker} stopped", WorkerName);
        }
    }

    /// <summary>
    /// Called when the queue has been empty for at least <see cref="QueueWorkerOptions.IdleTimeout"/>.
    /// Frequency is controlled by <see cref="QueueWorkerOptions.IdleMode"/>.
    /// Throwing from this hook fails the iteration (degrading worker status) so subclasses may surface or recover from dead connections.
    /// </summary>
    /// <param name="idleFor">Elapsed time since the current idle period started.</param>
    /// <param name="cancellationToken">Cancels the idle work.</param>
    /// <returns>A task representing the idle action.</returns>
    protected virtual Task OnIdleAsync(TimeSpan idleFor, CancellationToken cancellationToken) => Task.CompletedTask;

    private protected override void OnBeforeWorkerRun(bool isRestartOrStart)
    {
        base.OnBeforeWorkerRun(isRestartOrStart);
        _idleTracker.Reset();
    }

    private protected override void OnBeforeResumedHook()
    {
        base.OnBeforeResumedHook();
        _idleTracker.Reset();
    }

    /// <summary>Logs <c>Queue worker {Worker} is disabled</c>.</summary>
    /// <remarks><see cref="WorkerBase.LogDisabled"/> logs a different message. This override is the one the hosted loop calls.</remarks>
    protected override void LogDisabled()
    {
        Logger.LogInformation("Queue worker {Worker} is disabled", WorkerName);
    }

    /// <summary>
    /// One claim batch. Ignores <see cref="WorkerBase.IsEnabled"/>, does not sleep, and runs
    /// <see cref="PeriodicWorker.OnStartingAsync"/> only the first time for this instance.
    /// </summary>
    /// <param name="cancellationToken">Passed to <see cref="PeriodicWorker.RunIterationAsync"/>.</param>
    /// <returns>The iteration result for this claim. An empty queue is <see cref="WorkerIterationStatus.Succeeded"/> with a count of zero.</returns>
    public Task<WorkerIterationResult> RunBatchAsync(CancellationToken cancellationToken = default) =>
        RunIterationAsync(cancellationToken);

    /// <summary>
    /// Claims up to <see cref="QueueWorkerOptions.BatchSize"/> items for <see cref="QueueWorkerOptions.LeaseDuration"/>
    /// and runs <see cref="IWorkItemHandler{T}"/> for each, at most <see cref="QueueWorkerOptions.MaxConcurrency"/> at a time.
    /// An empty claim returns zero, which <see cref="PeriodicWorker"/> records as a successful heartbeat.
    /// Handled items also return zero so <c>worker.items.processed</c> is not counted again without an outcome.
    /// </summary>
    /// <param name="services">Ignored. Each item opens its own scope and resolves <see cref="IWorkItemHandler{T}"/> from that scope.</param>
    /// <param name="cancellationToken">
    /// Stops starting further items. Items not started, and a handler cancelled with this token, are released with no delay.
    /// </param>
    /// <returns>Zero after a claim that was acknowledged. Processed items are not included in this count.</returns>
    /// <remarks>
    /// <para>
    /// <see cref="PermanentWorkItemException"/>, or an attempt greater than or equal to <see cref="QueueWorkerOptions.MaxAttempts"/>, quarantines the item with <see cref="IWorkQueue{T}.FailAsync(WorkItem{T}, string, CancellationToken)"/>.
    /// Any other handler exception releases the item after <see cref="QueueWorkerOptions.RetryDelay"/> multiplied by the attempt.
    /// A non-positive retry delay waits zero. An overflow keeps <see cref="QueueWorkerOptions.RetryDelay"/> unchanged.
    /// </para>
    /// <para>
    /// An empty batch raises the next <see cref="Interval"/> by doubling from <see cref="QueueWorkerOptions.MinIdleDelay"/> up to <see cref="QueueWorkerOptions.MaxIdleDelay"/>.
    /// A batch that contains work sets the next interval to <see cref="QueueWorkerOptions.MinIdleDelay"/>.
    /// Heartbeat registration still sees <see cref="QueueWorkerOptions.MaxIdleDelay"/>, because <see cref="Interval"/> is read before this method updates the backoff.
    /// </para>
    /// <para>
    /// When <see cref="System.Diagnostics.Activity.Current"/> has a context, the item span is its child.
    /// When <see cref="WorkItem{T}.Headers"/> contains <c>traceparent</c> (and optional <c>tracestate</c>), that producer context becomes the parent so traces link across queues.
    /// <see cref="WorkerContext.Telemetry"/> records <c>done</c>, <c>retry</c>, or <c>failed</c> when it is set. A null telemetry object skips those counts. Cancellation releases the item and does not record one.
    /// An exception from complete, fail, or release is thrown after leftover items are released, so the iteration fails.
    /// </para>
    /// </remarks>
    protected override async Task<int> RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        _ = services;
        var options = Options.Get(WorkerName);
        if (options.AutoRenewLease)
        {
            QueueLeaseRenewal.EnsureSupported(_queue, WorkerName);
        }

        var iteration = Activity.Current?.Context;
        var claimTimestamp = Context.Time.GetTimestamp();
        var batch = await _queue.ClaimAsync(options.BatchSize, options.LeaseDuration, cancellationToken).ConfigureAwait(false);
        NoteIdle(options, batch.Count == 0);
        if (batch.Count == 0)
        {
            if (_idleTracker.TryCheckIdle(Context.Time.GetUtcNow(), options, out var idleFor))
            {
                await OnIdleAsync(idleFor, cancellationToken).ConfigureAwait(false);
            }

            return 0;
        }

        _idleTracker.RecordActivity();

        if (options.AutoRenewLease)
        {
            await ProcessBatchWithRenewalAsync(batch, options, claimTimestamp, cancellationToken, iteration)
                .ConfigureAwait(false);
            return 0;
        }

        // Item counts are recorded per outcome inside HandleItemAsync. Returning them here would
        // add a second worker.items.processed sample without an outcome tag.
        Exception? infrastructure = null;
        var outstanding = new Dictionary<string, WorkItem<T>>(StringComparer.Ordinal);
        foreach (var item in batch)
        {
            outstanding.Add(item.Id, item);
        }

        var started = new HashSet<string>(StringComparer.Ordinal);

        using var gate = new SemaphoreSlim(options.MaxConcurrency);
        var tasks = new List<Task>(batch.Count);
        foreach (var item in batch)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            try
            {
                await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            lock (started)
            {
                started.Add(item.Id);
            }

            tasks.Add(Task.Run(async () =>
            {
                try
                {
                    await HandleItemAsync(item, options, cancellationToken, iteration).ConfigureAwait(false);
                    lock (outstanding)
                    {
                        outstanding.Remove(item.Id);
                    }
                }
                catch (Exception exception)
                {
                    Logger.LogError(exception, "Queue ack failed for item {Id}", item.Id);
                    Interlocked.CompareExchange(ref infrastructure, exception, null);
                }
                finally
                {
                    gate.Release();
                }
            }, CancellationToken.None));
        }

        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        finally
        {
            WorkItem<T>[] leftover;
            lock (outstanding)
            {
                leftover = outstanding.Values.ToArray();
                outstanding.Clear();
            }

            foreach (var item in leftover)
            {
                bool wasStarted;
                lock (started)
                {
                    wasStarted = started.Contains(item.Id);
                }

                if (wasStarted)
                {
                    // The handler ran and settling it failed. Keep the attempt counted.
                    await _queue.ReleaseAsync(item, null, CancellationToken.None).ConfigureAwait(false);
                }
                else
                {
                    await _queue.ReturnUnprocessedAsync(item, null, CancellationToken.None).ConfigureAwait(false);
                }
            }
        }

        if (infrastructure is not null)
        {
            throw infrastructure;
        }

        return 0;
    }

    private async Task QuarantineOverLimitAsync(WorkItem<T> item, QueueWorkerOptions options, Activity? activity)
    {
        var reason = $"Attempt {item.Attempt} exceeds MaxAttempts ({options.MaxAttempts}); quarantined without running the handler.";
        Logger.LogError("Item {Id} exceeded MaxAttempts (attempt {Attempt} > {MaxAttempts}); quarantined without running the handler", item.Id, item.Attempt, options.MaxAttempts);
        activity?.SetTag("work.item.outcome", "failed");
        activity?.SetStatus(ActivityStatusCode.Error, reason);
        await _queue.FailAsync(item, reason, CancellationToken.None).ConfigureAwait(false);
        _telemetry?.RecordItem(WorkerName, "failed");
    }

    private async Task HandleItemAsync(
        WorkItem<T> item,
        QueueWorkerOptions options,
        CancellationToken cancellationToken,
        ActivityContext? parent)
    {
        using var activity = StartItemActivity(item, parent);
        activity?.SetTag("work.item.id", item.Id);
        activity?.SetTag("work.item.attempt", item.Attempt);
        if (item.PartitionKey is not null)
        {
            activity?.SetTag("work.item.partition", item.PartitionKey);
        }

        if (item.Attempt > options.MaxAttempts)
        {
            await QuarantineOverLimitAsync(item, options, activity).ConfigureAwait(false);
            return;
        }

        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            var handler = scope.ServiceProvider.GetRequiredService<IWorkItemHandler<T>>();
            await handler.HandleAsync(item, cancellationToken).ConfigureAwait(false);
            await _queue.CompleteAsync(item, CancellationToken.None).ConfigureAwait(false);
            activity?.SetTag("work.item.outcome", "done");
            activity?.SetStatus(ActivityStatusCode.Ok);
            _telemetry?.RecordItem(WorkerName, "done");
        }
        catch (Exception exception) when (exception is OperationCanceledException && cancellationToken.IsCancellationRequested)
        {
            activity?.SetTag("work.item.outcome", "released");
            await _queue.ReturnUnprocessedAsync(item, null, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is PermanentWorkItemException || item.Attempt >= options.MaxAttempts)
        {
            var reason = string.IsNullOrWhiteSpace(exception.Message) ? exception.GetType().Name : exception.Message;
            Logger.LogError(exception, "Item {Id} failed permanently (attempt {Attempt}): {Reason}", item.Id, item.Attempt, reason);
            activity?.AddException(exception);
            activity?.SetTag("work.item.outcome", "failed");
            activity?.SetStatus(ActivityStatusCode.Error, reason);
            await _queue.FailAsync(item, reason, CancellationToken.None).ConfigureAwait(false);
            _telemetry?.RecordItem(WorkerName, "failed");
        }
        catch (Exception exception)
        {
            Logger.LogWarning(exception, "Item {Id} failed (attempt {Attempt}), released", item.Id, item.Attempt);
            activity?.AddException(exception);
            activity?.SetTag("work.item.outcome", "retry");
            activity?.SetStatus(ActivityStatusCode.Error, exception.Message);
            await _queue.ReleaseAsync(item, RetryDelay(options, item.Attempt), CancellationToken.None).ConfigureAwait(false);
            _telemetry?.RecordItem(WorkerName, "retry");
        }
    }

    private Activity? StartItemActivity(WorkItem<T> item, ActivityContext? iteration)
    {
        var name = $"{WorkerName} item";
        if (TryReadProducerContext(item.Headers, out var producer))
        {
            ActivityLink[]? links = iteration is { } iterationContext
                ? [new ActivityLink(iterationContext)]
                : null;
            return WorkerTelemetry.Source.StartActivity(name, ActivityKind.Consumer, producer, tags: null, links: links);
        }

        return iteration is { } context
            ? WorkerTelemetry.Source.StartActivity(name, ActivityKind.Internal, context)
            : WorkerTelemetry.Source.StartActivity(name);
    }

    private static bool TryReadProducerContext(
        IReadOnlyDictionary<string, string>? headers,
        out ActivityContext context)
    {
        context = default;
        if (headers is null
            || !headers.TryGetValue("traceparent", out var traceparent)
            || string.IsNullOrWhiteSpace(traceparent))
        {
            return false;
        }

        headers.TryGetValue("tracestate", out var tracestate);
        return ActivityContext.TryParse(traceparent, tracestate, out context);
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

    private async Task ProcessBatchWithRenewalAsync(
        IReadOnlyList<WorkItem<T>> batch,
        QueueWorkerOptions options,
        long claimTimestamp,
        CancellationToken cancellationToken,
        ActivityContext? iteration)
    {
        QueueLeaseRenewal.TouchHeartbeat(Context.Heartbeat, WorkerName);

        var trackedItems = new TrackedItem[batch.Count];
        for (var i = 0; i < batch.Count; i++)
        {
            trackedItems[i] = new TrackedItem(batch[i], claimTimestamp, cancellationToken);
        }

        using var dispatchCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var renewalStopCts = new CancellationTokenSource();
        var renewalTask = RunRenewalLoopAsync(trackedItems, options, claimTimestamp, dispatchCts, renewalStopCts.Token);

        Exception? infrastructure = null;
        using var gate = new SemaphoreSlim(options.MaxConcurrency);
        var tasks = new List<Task>(batch.Count);

        try
        {
            foreach (var tracked in trackedItems)
            {
                if (dispatchCts.IsCancellationRequested)
                {
                    break;
                }

                if (tracked.IsTerminal)
                {
                    continue;
                }

                try
                {
                    await gate.WaitAsync(dispatchCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                if (dispatchCts.IsCancellationRequested || tracked.IsTerminal)
                {
                    gate.Release();
                    if (dispatchCts.IsCancellationRequested)
                    {
                        break;
                    }

                    continue;
                }

                tasks.Add(Task.Run(async () =>
                {
                    try
                    {
                        await HandleTrackedItemAsync(tracked, options, cancellationToken, iteration)
                            .ConfigureAwait(false);
                    }
                    catch (Exception exception)
                    {
                        Logger.LogError(exception, "Queue ack failed for item {Id}", tracked.Current.Id);
                        Interlocked.CompareExchange(ref infrastructure, exception, null);
                    }
                    finally
                    {
                        gate.Release();
                    }
                }, CancellationToken.None));
            }

            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                await renewalStopCts.CancelAsync().ConfigureAwait(false);
                await renewalTask.ConfigureAwait(false);
            }
            finally
            {
                foreach (var tracked in trackedItems)
                {
                    await tracked.Gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
                    try
                    {
                        if (tracked.State == TrackedItemState.Active)
                        {
                            tracked.State = TrackedItemState.Settling;
                            await _queue.ReturnUnprocessedAsync(tracked.Current, null, CancellationToken.None).ConfigureAwait(false);
                            tracked.State = TrackedItemState.Settled;
                        }
                    }
                    finally
                    {
                        tracked.Gate.Release();
                    }
                }

                foreach (var tracked in trackedItems)
                {
                    tracked.Dispose();
                }
            }
        }

        if (infrastructure is not null)
        {
            throw infrastructure;
        }
    }

    private async Task RunRenewalLoopAsync(
        TrackedItem[] trackedItems,
        QueueWorkerOptions options,
        long claimTimestamp,
        CancellationTokenSource dispatchCts,
        CancellationToken renewalStopToken)
    {
        var renewalInterval = QueueLeaseRenewal.RenewalInterval(options.LeaseDuration);
        var nextWait = renewalInterval;
        var consecutiveErrors = 0;

        while (!renewalStopToken.IsCancellationRequested)
        {
            var elapsed = Context.Time.GetElapsedTime(claimTimestamp);
            var timeUntilCap = options.MaxRenewalDuration - elapsed;
            if (timeUntilCap <= TimeSpan.Zero)
            {
                TriggerCapReached(trackedItems, dispatchCts);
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
                TriggerCapReached(trackedItems, dispatchCts);
                return;
            }

            var acquired = new List<TrackedItem>(trackedItems.Length);
            var hasSettling = false;
            for (var i = 0; i < trackedItems.Length; i++)
            {
                var tracked = trackedItems[i];
                if (tracked.Gate.Wait(0))
                {
                    if (tracked.State == TrackedItemState.Active)
                    {
                        acquired.Add(tracked);
                    }
                    else
                    {
                        tracked.Gate.Release();
                    }
                }
                else if (tracked.State == TrackedItemState.Settling)
                {
                    hasSettling = true;
                }
            }

            if (acquired.Count == 0)
            {
                if (!hasSettling)
                {
                    return;
                }

                nextWait = renewalInterval;
                continue;
            }

            var snapshot = new WorkItem<T>[acquired.Count];
            for (var i = 0; i < acquired.Count; i++)
            {
                snapshot[i] = acquired[i].Current;
            }

            var callStartTimestamp = Context.Time.GetTimestamp();
            try
            {
                var renewed = await _queue.RenewLeaseBatchAsync(snapshot, options.LeaseDuration, renewalStopToken)
                    .ConfigureAwait(false);

                consecutiveErrors = 0;
                nextWait = renewalInterval;
                // Mark every lost lease before cancelling any handler. Cancelling a handler frees a
                // concurrency slot, and the dispatcher must not start another item whose lease is lost.
                for (var i = 0; i < acquired.Count; i++)
                {
                    if (!renewed.ContainsKey(acquired[i].Current.Id) && acquired[i].State == TrackedItemState.Active)
                    {
                        acquired[i].State = TrackedItemState.LeaseLost;
                        acquired[i].PendingLeaseLost = true;
                    }
                }

                var renewedAny = false;
                for (var i = 0; i < acquired.Count; i++)
                {
                    var tracked = acquired[i];
                    if (renewed.TryGetValue(tracked.Current.Id, out var newLeaseUntil))
                    {
                        tracked.Current = tracked.Current with { LeaseUntil = newLeaseUntil };
                        tracked.LeaseStartTimestamp = callStartTimestamp;
                        renewedAny = true;
                    }
                    else
                    {
                        MarkItemLeaseLost(tracked);
                    }
                }

                if (renewedAny)
                {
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
                    "Transient error renewing leases for queue worker {Worker}; retrying until known lease expiry",
                    WorkerName);

                var minRemaining = TimeSpan.MaxValue;
                var anyStillActive = false;
                for (var i = 0; i < acquired.Count; i++)
                {
                    var expired = acquired[i];
                    if (expired.State == TrackedItemState.Active
                        && options.LeaseDuration - Context.Time.GetElapsedTime(expired.LeaseStartTimestamp) <= TimeSpan.Zero)
                    {
                        expired.State = TrackedItemState.LeaseLost;
                        expired.PendingLeaseLost = true;
                    }
                }

                for (var i = 0; i < acquired.Count; i++)
                {
                    var tracked = acquired[i];
                    var remaining = options.LeaseDuration - Context.Time.GetElapsedTime(tracked.LeaseStartTimestamp);
                    if (tracked.PendingLeaseLost || remaining <= TimeSpan.Zero)
                    {
                        MarkItemLeaseLost(tracked);
                    }
                    else
                    {
                        anyStillActive = true;
                        if (remaining < minRemaining)
                        {
                            minRemaining = remaining;
                        }
                    }
                }

                if (!anyStillActive && !hasSettling)
                {
                    return;
                }

                var remainingCap = options.MaxRenewalDuration - Context.Time.GetElapsedTime(claimTimestamp);
                if (remainingCap <= TimeSpan.Zero)
                {
                    TriggerCapReached(trackedItems, dispatchCts);
                    return;
                }

                nextWait = anyStillActive
                    ? QueueLeaseRenewal.RetryDelay(renewalInterval, minRemaining, remainingCap, consecutiveErrors)
                    : renewalInterval;
            }
            finally
            {
                for (var i = 0; i < acquired.Count; i++)
                {
                    acquired[i].Gate.Release();
                }
            }
        }
    }

    private void MarkItemLeaseLost(TrackedItem tracked)
    {
        if (tracked.PendingLeaseLost)
        {
            tracked.PendingLeaseLost = false;
        }
        else if (tracked.State != TrackedItemState.Active)
        {
            return;
        }

        tracked.State = TrackedItemState.LeaseLost;
        Logger.LogWarning(
            "Lease lost for item {Id} (attempt {Attempt}) in queue worker {Worker}",
            tracked.Current.Id,
            tracked.Current.Attempt,
            WorkerName);
        _telemetry?.RecordItem(WorkerName, QueueLeaseRenewal.LeaseLostOutcome);
        tracked.CancelHandler();
    }

    private static void TriggerCapReached(TrackedItem[] trackedItems, CancellationTokenSource dispatchCts)
    {
        try
        {
            dispatchCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        for (var i = 0; i < trackedItems.Length; i++)
        {
            var tracked = trackedItems[i];
            if (tracked.State == TrackedItemState.Active)
            {
                tracked.CapReached = true;
                tracked.CancelHandler();
            }
        }
    }

    private async Task HandleTrackedItemAsync(
        TrackedItem tracked,
        QueueWorkerOptions options,
        CancellationToken iterationCancellationToken,
        ActivityContext? parent)
    {
        var initialItem = tracked.Current;
        using var activity = StartItemActivity(initialItem, parent);
        activity?.SetTag("work.item.id", initialItem.Id);
        activity?.SetTag("work.item.attempt", initialItem.Attempt);
        if (initialItem.PartitionKey is not null)
        {
            activity?.SetTag("work.item.partition", initialItem.PartitionKey);
        }

        if (initialItem.Attempt > options.MaxAttempts)
        {
            await tracked.Gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                if (tracked.State == TrackedItemState.LeaseLost)
                {
                    activity?.SetTag("work.item.outcome", QueueLeaseRenewal.LeaseLostOutcome);
                    return;
                }

                tracked.State = TrackedItemState.Settling;
                await QuarantineOverLimitAsync(tracked.Current, options, activity).ConfigureAwait(false);
                tracked.State = TrackedItemState.Settled;
            }
            finally
            {
                tracked.Gate.Release();
            }

            return;
        }

        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            var handler = scope.ServiceProvider.GetRequiredService<IWorkItemHandler<T>>();
            if (tracked.State == TrackedItemState.LeaseLost)
            {
                activity?.SetTag("work.item.outcome", QueueLeaseRenewal.LeaseLostOutcome);
                return;
            }

            await handler.HandleAsync(initialItem, tracked.ItemCts.Token).ConfigureAwait(false);

            await tracked.Gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                if (tracked.State == TrackedItemState.LeaseLost)
                {
                    activity?.SetTag("work.item.outcome", QueueLeaseRenewal.LeaseLostOutcome);
                    return;
                }

                tracked.State = TrackedItemState.Settling;
                await _queue.CompleteAsync(tracked.Current, CancellationToken.None).ConfigureAwait(false);
                tracked.State = TrackedItemState.Settled;
            }
            finally
            {
                tracked.Gate.Release();
            }

            activity?.SetTag("work.item.outcome", "done");
            activity?.SetStatus(ActivityStatusCode.Ok);
            _telemetry?.RecordItem(WorkerName, "done");
        }
        catch (Exception) when (tracked.State == TrackedItemState.LeaseLost)
        {
            activity?.SetTag("work.item.outcome", QueueLeaseRenewal.LeaseLostOutcome);
        }
        catch (OperationCanceledException) when (tracked.CapReached && !iterationCancellationToken.IsCancellationRequested)
        {
            var capException = new TimeoutException(
                $"Work item '{initialItem.Id}' exceeded MaxRenewalDuration ({options.MaxRenewalDuration}).");
            await SettleTrackedFailureAsync(tracked, options, capException, activity).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is OperationCanceledException && iterationCancellationToken.IsCancellationRequested)
        {
            await tracked.Gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                if (tracked.State == TrackedItemState.LeaseLost)
                {
                    activity?.SetTag("work.item.outcome", QueueLeaseRenewal.LeaseLostOutcome);
                    return;
                }

                tracked.State = TrackedItemState.Settling;
                await _queue.ReturnUnprocessedAsync(tracked.Current, null, CancellationToken.None).ConfigureAwait(false);
                tracked.State = TrackedItemState.Settled;
            }
            finally
            {
                tracked.Gate.Release();
            }

            activity?.SetTag("work.item.outcome", "released");
        }
        catch (Exception exception)
        {
            await SettleTrackedFailureAsync(tracked, options, exception, activity).ConfigureAwait(false);
        }
    }

    private async Task SettleTrackedFailureAsync(
        TrackedItem tracked,
        QueueWorkerOptions options,
        Exception exception,
        Activity? activity)
    {
        bool permanent;
        WorkItem<T> current;
        string reason;
        await tracked.Gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (tracked.State == TrackedItemState.LeaseLost)
            {
                activity?.SetTag("work.item.outcome", QueueLeaseRenewal.LeaseLostOutcome);
                return;
            }

            tracked.State = TrackedItemState.Settling;
            current = tracked.Current;
            permanent = exception is PermanentWorkItemException || current.Attempt >= options.MaxAttempts;
            reason = string.IsNullOrWhiteSpace(exception.Message) ? exception.GetType().Name : exception.Message;
            if (permanent)
            {
                Logger.LogError(exception, "Item {Id} failed permanently (attempt {Attempt}): {Reason}", current.Id, current.Attempt, reason);
                activity?.AddException(exception);
                activity?.SetTag("work.item.outcome", "failed");
                activity?.SetStatus(ActivityStatusCode.Error, reason);
                await _queue.FailAsync(current, reason, CancellationToken.None).ConfigureAwait(false);
            }
            else
            {
                Logger.LogWarning(exception, "Item {Id} failed (attempt {Attempt}), released", current.Id, current.Attempt);
                activity?.AddException(exception);
                activity?.SetTag("work.item.outcome", "retry");
                activity?.SetStatus(ActivityStatusCode.Error, exception.Message);
                await _queue.ReleaseAsync(current, RetryDelay(options, current.Attempt), CancellationToken.None).ConfigureAwait(false);
            }

            tracked.State = TrackedItemState.Settled;
        }
        finally
        {
            tracked.Gate.Release();
        }

        _telemetry?.RecordItem(WorkerName, permanent ? "failed" : "retry");
    }

    private enum TrackedItemState
    {
        Active,
        Settling,
        Settled,
        LeaseLost,
    }

    private sealed class TrackedItem : IDisposable
    {
        private volatile TrackedItemState _state = TrackedItemState.Active;
        private volatile bool _capReached;

        public TrackedItem(WorkItem<T> item, long claimTimestamp, CancellationToken iterationCancellationToken)
        {
            Current = item;
            LeaseStartTimestamp = claimTimestamp;
            ItemCts = CancellationTokenSource.CreateLinkedTokenSource(iterationCancellationToken);
        }

        public WorkItem<T> Current { get; set; }

        public long LeaseStartTimestamp { get; set; }

        public SemaphoreSlim Gate { get; } = new(1, 1);

        public CancellationTokenSource ItemCts { get; }

        public TrackedItemState State
        {
            get => _state;
            set => _state = value;
        }

        public bool CapReached
        {
            get => _capReached;
            set => _capReached = value;
        }

        public bool IsTerminal => _state != TrackedItemState.Active || _capReached;

        // Written and read under Gate during one renewal.
        public bool PendingLeaseLost { get; set; }

        public void CancelHandler()
        {
            try
            {
                ItemCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        public void Dispose()
        {
            ItemCts.Dispose();
            Gate.Dispose();
        }
    }

    private static TimeSpan RetryDelay(QueueWorkerOptions options, int attempt)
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
}
