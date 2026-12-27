using System.Diagnostics;

using WorkerKit.Abstractions.Workers;
namespace WorkerKit.Hosting.Workers;

/// <summary>
/// Shared loop for a cron-scheduled connector. Each iteration opens a scope, then records a heartbeat.
/// A failed iteration is logged and retried at the next occurrence. Cancellation stops the loop without failing the host.
/// <see cref="IWorkerIterationObserver"/> records the iteration span and metrics when <c>run</c> enables OpenTelemetry.
/// </summary>
/// <remarks>
/// The hosted loop waits on <see cref="WorkerContext.Time"/> until the next <see cref="Schedule"/> occurrence.
/// Waits longer than <see cref="MaxWaitSlice"/> are split so a yearly schedule does not overflow a timer.
/// <see cref="NoOpWorkerIterationObserver"/> records nothing when the host has not replaced it.
/// </remarks>
/// <example>
/// <code>
/// public sealed class NightlyExportWorker : ScheduledWorker
/// {
///     public NightlyExportWorker(WorkerContext context)
///         : base(context)
///     {
///     }
///
///     protected override string WorkerName => "nightly-export";
///
///     protected override CronSchedule Schedule => CronSchedule.Parse("0 2 * * *");
///
///     protected override Task&lt;int&gt; RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken)
///     {
///         return Task.FromResult(0);
///     }
/// }
/// </code>
/// </example>
public abstract class ScheduledWorker : WorkerBase, IWorkerIterations
{
    /// <summary>
    /// Longest single delay the hosted loop requests from <see cref="WorkerContext.Time"/>.
    /// The value is 24 hours, which stays inside the timer limit of about 49.7 days.
    /// </summary>
    internal static readonly TimeSpan MaxWaitSlice = TimeSpan.FromHours(24);

    private readonly IServiceScopeFactory _scopes;
    private readonly IWorkerHeartbeat _heartbeat;
    private readonly IWorkerIterationObserver _observer;
    private int _registered;
    private int _started;
    private volatile bool _lastIterationFailed;

    /// <summary>Stores <paramref name="context"/> and creates <see cref="WorkerBase.Logger"/> for the concrete worker type.</summary>
    /// <param name="context">Scopes, heartbeat, observer, logger factory, telemetry, and clock.</param>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
    protected ScheduledWorker(WorkerContext context)
        : base(context)
    {
        _scopes = context.Scopes;
        _heartbeat = context.Heartbeat;
        _observer = context.Observer;
    }

    internal override WorkerKind StatusKind => WorkerKind.Scheduled;

    /// <summary>Cron schedule that decides when the hosted loop runs. Read on every wait and when the heartbeat is registered.</summary>
    protected abstract CronSchedule Schedule { get; }

    /// <summary>
    /// When true, the hosted loop runs the first iteration immediately and then waits for later occurrences.
    /// The default is false, which waits for the next occurrence before the first iteration.
    /// <see cref="RunIterationAsync"/> ignores this switch and runs immediately.
    /// </summary>
    protected virtual bool RunOnStartup => false;

    /// <summary>
    /// Runs once before the first iteration of this instance, from the hosted loop or from
    /// <see cref="RunIterationAsync"/>. A later call does not run it again.
    /// The hosted loop skips it when <see cref="WorkerBase.IsEnabled"/> is false.
    /// </summary>
    /// <param name="cancellationToken">Token from the hosted loop or from <see cref="RunIterationAsync"/>.</param>
    /// <returns>A completed task. A subclass can return its own startup work.</returns>
    /// <remarks>An exception propagates and clears the started flag, so the next iteration tries again. The heartbeat is not registered until this task completes.</remarks>
    protected virtual Task OnStartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// One unit of work. Return the number of items processed. An empty result is still a success.
    /// Throw to record a failed iteration. Use <paramref name="services"/> for scoped services.
    /// </summary>
    /// <param name="services">Scope created for this iteration and disposed when it finishes.</param>
    /// <param name="cancellationToken">Cancels this iteration. Cancellation is reported as <see cref="WorkerIterationStatus.Abandoned"/>.</param>
    /// <returns>The number of items processed. Zero is still a successful heartbeat.</returns>
    protected abstract Task<int> RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken);

    /// <summary>
    /// Runs <see cref="OnStartingAsync"/> once for this instance, registers the heartbeat on the first call,
    /// runs <see cref="RunOnceAsync"/> once, and records the outcome.
    /// Does not wait for <see cref="Schedule"/> and does not consult <see cref="WorkerBase.IsEnabled"/>: a disabled worker still runs here.
    /// A later call does not register again, because registration resets the heartbeat, and does not run
    /// <see cref="OnStartingAsync"/> again.
    /// </summary>
    /// <param name="cancellationToken">Cancels <see cref="RunOnceAsync"/>. The heartbeat is not updated and the result is <see cref="WorkerIterationStatus.Abandoned"/>.</param>
    /// <returns>
    /// Succeeded with the count from <see cref="RunOnceAsync"/>, Failed with that exception, or Abandoned when <paramref name="cancellationToken"/> cancels the work.
    /// </returns>
    /// <exception cref="InvalidOperationException"><see cref="Schedule"/> has no next occurrence the first time this instance registers its heartbeat.</exception>
    /// <remarks>
    /// <see cref="IWorkerIterationObserver"/> is called around the work. <see cref="NoOpWorkerIterationObserver"/> records nothing.
    /// An exception from <see cref="OnStartingAsync"/> propagates, and a later call runs startup again.
    /// </remarks>
    public async Task<WorkerIterationResult> RunIterationAsync(CancellationToken cancellationToken = default)
    {
        await EnsureStartedAsync(cancellationToken).ConfigureAwait(false);
        EnsureRegistered();
        var started = Stopwatch.GetTimestamp();
        _observer.IterationStarting(WorkerName);
        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            var items = await RunOnceAsync(scope.ServiceProvider, cancellationToken).ConfigureAwait(false);
            _observer.IterationSucceeded(WorkerName, Stopwatch.GetElapsedTime(started), items);
            _heartbeat.Success(WorkerName);
            _lastIterationFailed = false;
            Context.Status.ReportSuccess(WorkerName);
            TransitionState(WorkerState.Running);
            return new WorkerIterationResult(WorkerName, WorkerIterationStatus.Succeeded, items, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _observer.IterationAbandoned(WorkerName);
            return new WorkerIterationResult(WorkerName, WorkerIterationStatus.Abandoned, 0, null);
        }
        catch (Exception exception)
        {
            _observer.IterationFailed(WorkerName, Stopwatch.GetElapsedTime(started), exception);
            _heartbeat.Failure(WorkerName, exception);
            _lastIterationFailed = true;
            Context.Status.ReportFailure(WorkerName, exception);
            TransitionState(WorkerState.Degraded, exception.Message);
            Logger.LogError(exception, "Worker {Worker} iteration failed and will be retried", WorkerName);
            return new WorkerIterationResult(WorkerName, WorkerIterationStatus.Failed, 0, exception);
        }
    }

    private protected override void OnBeforeWorkerRun(bool isRestartOrStart)
    {
        if (isRestartOrStart)
        {
            RefreshHeartbeatIfRegistered();
        }
    }

    private protected override void OnBeforeResumedHook()
    {
        RefreshHeartbeatIfRegistered();
    }

    private protected override WorkerState GetResumedState() =>
        _lastIterationFailed ? WorkerState.Degraded : WorkerState.Running;

    /// <summary>
    /// Registers the heartbeat, optionally runs once when <see cref="RunOnStartup"/> is true,
    /// and then repeats <see cref="RunIterationAsync"/> at each later <see cref="Schedule"/> occurrence until
    /// <paramref name="cancellationToken"/> is cancelled.
    /// </summary>
    /// <param name="cancellationToken">Stops the loop. Cancellation during an iteration abandons that iteration and ends the loop. Cancellation during a wait ends the loop.</param>
    /// <returns>A task that completes when this run ends.</returns>
    /// <exception cref="InvalidOperationException"><see cref="Schedule"/> has no next occurrence when the heartbeat is first registered.</exception>
    protected override async Task ExecuteWorkerAsync(CancellationToken cancellationToken)
    {
        EnsureRegistered();

        DateTimeOffset? lastOccurrence = null;
        if (RunOnStartup)
        {
            await WaitIfPausedAsync(cancellationToken).ConfigureAwait(false);
            var result = await RunIterationAsync(cancellationToken).ConfigureAwait(false);
            if (result.Status == WorkerIterationStatus.Abandoned)
            {
                return;
            }

            lastOccurrence = Context.Time.GetUtcNow();
            await WaitIfPausedAsync(cancellationToken).ConfigureAwait(false);
        }

        while (!cancellationToken.IsCancellationRequested)
        {
            await WaitIfPausedAsync(cancellationToken).ConfigureAwait(false);

            var due = NextDue(lastOccurrence);
            try
            {
                var reached = await WaitUntilAsync(due, cancellationToken).ConfigureAwait(false);
                if (!reached)
                {
                    await WaitIfPausedAsync(cancellationToken).ConfigureAwait(false);
                    continue;
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }

            await WaitIfPausedAsync(cancellationToken).ConfigureAwait(false);

            var iteration = await RunIterationAsync(cancellationToken).ConfigureAwait(false);
            if (iteration.Status == WorkerIterationStatus.Abandoned)
            {
                break;
            }

            lastOccurrence = due;
            var now = Context.Time.GetUtcNow();
            if (lastOccurrence < now)
            {
                lastOccurrence = now;
            }

            await WaitIfPausedAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private DateTimeOffset NextDue(DateTimeOffset? lastOccurrence)
    {
        var now = Context.Time.GetUtcNow();
        var from = lastOccurrence is { } previous && previous > now ? previous : now;
        var inclusive = lastOccurrence is null;
        var next = Schedule.GetNextOccurrence(from, inclusive);
        if (next is null && inclusive)
        {
            next = Schedule.GetNextOccurrence(from.AddTicks(1), inclusive: false);
        }

        if (next is null)
        {
            throw new InvalidOperationException(
                $"Worker '{WorkerName}' schedule '{Schedule.Expression}' has no next occurrence.");
        }

        if (lastOccurrence is { } ran && next <= ran)
        {
            next = Schedule.GetNextOccurrence(ran.AddTicks(1), inclusive: false);
            if (next is null)
            {
                throw new InvalidOperationException(
                    $"Worker '{WorkerName}' schedule '{Schedule.Expression}' has no next occurrence.");
            }
        }

        return next.Value;
    }

    private async Task<bool> WaitUntilAsync(DateTimeOffset due, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var now = Context.Time.GetUtcNow();
            var remaining = due - now;
            if (remaining <= TimeSpan.Zero)
            {
                return true;
            }

            var slice = remaining > MaxWaitSlice ? MaxWaitSlice : remaining;
            var completed = await DelayInterruptibleForPauseAsync(slice, cancellationToken).ConfigureAwait(false);
            if (!completed)
            {
                return false;
            }
        }

        return false;
    }

    private async Task EnsureStartedAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.CompareExchange(ref _started, 1, 0) != 0)
        {
            return;
        }

        try
        {
            await OnStartingAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            Interlocked.Exchange(ref _started, 0);
            throw;
        }
    }

    private void EnsureRegistered()
    {
        if (Interlocked.CompareExchange(ref _registered, 1, 0) != 0)
        {
            return;
        }

        TimeSpan interval;
        try
        {
            interval = RegistrationInterval();
        }
        catch
        {
            Interlocked.Exchange(ref _registered, 0);
            throw;
        }

        _heartbeat.Register(WorkerName, interval);
        Context.Status.Register(WorkerName, StatusKind, ConfiguredType);
    }

    private void RefreshHeartbeatIfRegistered()
    {
        if (Volatile.Read(ref _registered) == 0)
        {
            return;
        }

        try
        {
            _heartbeat.Register(WorkerName, RegistrationInterval());
        }
        catch (InvalidOperationException)
        {
            // Schedule may have no further occurrence; next wait will report as usual.
        }
    }

    private TimeSpan RegistrationInterval()
    {
        var schedule = Schedule ?? throw new InvalidOperationException($"Worker '{WorkerName}' schedule is required.");
        var now = Context.Time.GetUtcNow();
        var first = schedule.GetNextOccurrence(now, inclusive: true);
        if (first is null)
        {
            throw new InvalidOperationException(
                $"Worker '{WorkerName}' schedule '{schedule.Expression}' has no next occurrence.");
        }

        if (first <= now)
        {
            first = schedule.GetNextOccurrence(now.AddTicks(1), inclusive: false);
            if (first is null)
            {
                throw new InvalidOperationException(
                    $"Worker '{WorkerName}' schedule '{schedule.Expression}' has no next occurrence.");
            }
        }

        var second = schedule.GetNextOccurrence(first.Value, inclusive: false);
        if (second is null)
        {
            throw new InvalidOperationException(
                $"Worker '{WorkerName}' schedule '{schedule.Expression}' has no next occurrence.");
        }

        var gap = second.Value - first.Value;
        if (gap <= TimeSpan.Zero)
        {
            throw new InvalidOperationException(
                $"Worker '{WorkerName}' schedule '{schedule.Expression}' produced a non-positive occurrence gap.");
        }

        return gap;
    }
}
