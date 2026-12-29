using System.Diagnostics;

using WorkerKit.Abstractions.Workers;
namespace WorkerKit.Hosting.Workers;

/// <summary>
/// Shared loop for a periodic connector. Each iteration opens a scope, then records a heartbeat.
/// A failed iteration is logged and retried. Cancellation stops the loop without failing the host.
/// <see cref="IWorkerIterationObserver"/> records the iteration span and metrics when <c>run</c> enables OpenTelemetry.
/// </summary>
/// <remarks>
/// The hosted loop waits on <see cref="WorkerContext.Time"/> between iterations.
/// When <see cref="Window"/> is set, that wait is until the next occurrence instead of <see cref="Interval"/>.
/// <see cref="NoOpWorkerIterationObserver"/> records nothing when the host has not replaced it.
/// </remarks>
/// <example>
/// <code>
/// public sealed class ForecastWorker : PeriodicWorker
/// {
///     public ForecastWorker(WorkerContext context)
///         : base(context)
///     {
///     }
///
///     protected override string WorkerName => "open-meteo";
///
///     protected override TimeSpan Interval => TimeSpan.FromMinutes(15);
///
///     protected override Task&lt;int&gt; RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken)
///     {
///         return Task.FromResult(0);
///     }
/// }
/// </code>
/// </example>
public abstract class PeriodicWorker : WorkerBase, IWorkerIterations
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IWorkerHeartbeat _heartbeat;
    private readonly IWorkerIterationObserver _observer;
    private int _registered;
    private int _started;
    private volatile bool _lastIterationFailed;

    /// <summary>Stores <paramref name="context"/> and creates <see cref="WorkerBase.Logger"/> for the concrete worker type.</summary>
    /// <param name="context">Scopes, heartbeat, observer, logger factory, telemetry, and clock.</param>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
    protected PeriodicWorker(WorkerContext context)
        : base(context)
    {
        _scopes = context.Scopes;
        _heartbeat = context.Heartbeat;
        _observer = context.Observer;
    }

    internal override WorkerKind StatusKind => WorkerKind.Periodic;

    /// <summary>Delay after each iteration when <see cref="Window"/> is null. Must be positive. Read on every iteration.</summary>
    protected abstract TimeSpan Interval { get; }

    /// <summary>
    /// When false, the hosted loop in interval mode waits one <see cref="Interval"/> before the first iteration.
    /// The default is true, which runs the first iteration immediately.
    /// </summary>
    /// <remarks>
    /// The heartbeat is registered before the wait, so the worker is visible to health checks while it waits.
    /// <see cref="OnStartingAsync"/> still runs at the first iteration. A pause during the wait does not move the deadline,
    /// and a restart waits again. The setting is ignored when <see cref="Window"/> is set, because the window already
    /// waits for its next occurrence. <see cref="RunIterationAsync"/> ignores this setting and runs immediately.
    /// </remarks>
    protected virtual bool RunOnStartup => true;

    /// <summary>
    /// When non-null, the hosted loop waits until <see cref="Workers.Window.NextOccurrence"/> before each iteration
    /// instead of waiting <see cref="Interval"/> after each iteration.
    /// The heartbeat interval is the gap between two occurrences when that gap is longer than <see cref="Interval"/>.
    /// <see cref="RunIterationAsync"/> does not wait.
    /// </summary>
    /// <remarks>The default is null, which keeps the interval delay. A daily window is <see cref="Workers.Window.DailyAt"/>.</remarks>
    protected virtual Window? Window => null;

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
    /// Does not delay, does not wait for <see cref="Window"/>, and does not consult <see cref="WorkerBase.IsEnabled"/>: a disabled worker still runs here.
    /// A later call does not register again, because registration resets the heartbeat, and does not run
    /// <see cref="OnStartingAsync"/> again.
    /// A non-positive <see cref="Interval"/> on the first call throws
    /// <see cref="InvalidOperationException"/> with the same message as the hosted loop.
    /// </summary>
    /// <param name="cancellationToken">Cancels <see cref="RunOnceAsync"/>. The heartbeat is not updated and the result is <see cref="WorkerIterationStatus.Abandoned"/>.</param>
    /// <returns>
    /// Succeeded with the count from <see cref="RunOnceAsync"/>, Failed with that exception, or Abandoned when <paramref name="cancellationToken"/> cancels the work.
    /// </returns>
    /// <exception cref="InvalidOperationException"><see cref="Interval"/> is zero or negative the first time this instance registers its heartbeat.</exception>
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

    private protected virtual TimeSpan? PostIterationDelayOverride => null;

    private protected override WorkerState GetResumedState() =>
        _lastIterationFailed ? WorkerState.Degraded : WorkerState.Running;

    /// <summary>
    /// Repeats <see cref="RunIterationAsync"/> until <paramref name="cancellationToken"/> is cancelled,
    /// observing cooperative pause checkpoints between iterations and sleeps.
    /// </summary>
    /// <param name="cancellationToken">Stops the loop. Cancellation during an iteration abandons that iteration and ends the loop. Cancellation during the delay ends the loop.</param>
    /// <returns>A task that completes when this run ends.</returns>
    /// <exception cref="InvalidOperationException"><see cref="Interval"/> is zero or negative when the heartbeat is first registered.</exception>
    protected override async Task ExecuteWorkerAsync(CancellationToken cancellationToken)
    {
        if (Window is not null)
        {
            EnsureRegistered();
        }
        else if (!RunOnStartup)
        {
            EnsureRegistered();
            if (!await WaitForStartupDelayAsync(cancellationToken).ConfigureAwait(false))
            {
                return;
            }
        }

        var skipCurrentOccurrence = false;
        while (!cancellationToken.IsCancellationRequested)
        {
            await WaitIfPausedAsync(cancellationToken).ConfigureAwait(false);

            if (Window is { } window)
            {
                var now = Context.Time.GetUtcNow();
                var due = window.NextOccurrence(skipCurrentOccurrence ? now.AddTicks(1) : now);
                var delay = due - now;
                if (delay > TimeSpan.Zero)
                {
                    try
                    {
                        var completed = await DelayInterruptibleForPauseAsync(delay, cancellationToken).ConfigureAwait(false);
                        if (!completed)
                        {
                            continue;
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }

            await WaitIfPausedAsync(cancellationToken).ConfigureAwait(false);

            var result = await RunIterationAsync(cancellationToken).ConfigureAwait(false);
            if (result.Status == WorkerIterationStatus.Abandoned)
            {
                break;
            }

            await WaitIfPausedAsync(cancellationToken).ConfigureAwait(false);

            if (Window is not null)
            {
                skipCurrentOccurrence = true;
                continue;
            }

            var overrideDelay = PostIterationDelayOverride;
            if (overrideDelay is { } explicitDelay)
            {
                if (explicitDelay <= TimeSpan.Zero)
                {
                    continue;
                }

                try
                {
                    var completedOverride = await DelayInterruptibleForPauseAsync(explicitDelay, cancellationToken).ConfigureAwait(false);
                    if (!completedOverride)
                    {
                        await WaitIfPausedAsync(cancellationToken).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                continue;
            }

            var idle = Interval;
            if (idle <= TimeSpan.Zero)
            {
                idle = TimeSpan.FromSeconds(1);
            }

            try
            {
                var completed = await DelayInterruptibleForPauseAsync(idle, cancellationToken).ConfigureAwait(false);
                if (!completed)
                {
                    await WaitIfPausedAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task<bool> WaitForStartupDelayAsync(CancellationToken cancellationToken)
    {
        var deadline = Context.Time.GetUtcNow() + Interval;
        while (true)
        {
            await WaitIfPausedAsync(cancellationToken).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested)
            {
                return false;
            }

            var remaining = deadline - Context.Time.GetUtcNow();
            if (remaining <= TimeSpan.Zero)
            {
                return true;
            }

            try
            {
                await DelayInterruptibleForPauseAsync(remaining, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }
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
            // Interval may be temporarily invalid; next iteration will validate as usual.
        }
    }

    private TimeSpan RegistrationInterval()
    {
        var interval = Interval;
        if (interval <= TimeSpan.Zero)
        {
            throw new InvalidOperationException($"Worker '{WorkerName}' interval must be positive.");
        }

        var window = Window;
        if (window is null)
        {
            return interval;
        }

        var now = Context.Time.GetUtcNow();
        var first = window.NextOccurrence(now);
        if (first <= now)
        {
            first = window.NextOccurrence(now.AddTicks(1));
        }

        var second = window.NextOccurrence(first.AddTicks(1));
        var gap = second - first;
        return gap > interval ? gap : interval;
    }
}
