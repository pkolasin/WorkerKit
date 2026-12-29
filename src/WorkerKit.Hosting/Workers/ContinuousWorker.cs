using WorkerKit.Abstractions.Workers;
using WorkerKit.Hosting.Health;

namespace WorkerKit.Hosting.Workers;

/// <summary>
/// Base class for long-running continuous workers (such as network listeners, serial/socket loops, or stream consumers)
/// with isolated supervision, exponential backoff with jitter, permanent failure handling, status reporting, and an optional inactivity watchdog.
/// </summary>
public abstract class ContinuousWorker : WorkerBase
{
    private WorkerRestartPolicy? _configuredRestart;
    private ActivityWatchdogOptions? _configuredWatchdog;
    private bool _optionsResolved;
    private long _lastActivityUtcTicks;
    private bool _manualDegraded;
    private bool _watchdogDegraded;
    private int _inactivityEpisodeActive;

    /// <summary>Initializes the continuous worker using the concrete type name as the default <see cref="WorkerName"/>.</summary>
    /// <param name="context">Shared worker infrastructure services.</param>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
    protected ContinuousWorker(WorkerContext context)
        : this(context, workerName: null)
    {
    }

    /// <summary>Initializes the continuous worker with an explicit <paramref name="workerName"/>.</summary>
    /// <param name="context">Shared worker infrastructure services.</param>
    /// <param name="workerName">Stable name used in status reporting and logs, or <see langword="null"/> to default to the type name.</param>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
    protected ContinuousWorker(WorkerContext context, string? workerName)
        : base(context, workerName)
    {
    }

    /// <summary>Stable worker name used in status snapshots, health checks, and logs.</summary>
    protected override string WorkerName => ExplicitWorkerName ?? GetType().Name;

    internal override WorkerKind StatusKind => WorkerKind.Continuous;

    private protected override bool SupportsRestartAndWatchdog => true;

    /// <summary>Supervision restart policy. Default is <see cref="WorkerRestartPolicy.Default"/>.</summary>
    protected virtual WorkerRestartPolicy RestartPolicy => _configuredRestart ?? WorkerRestartPolicy.Default;

    /// <summary>Optional inactivity watchdog configuration. Default is <see langword="null"/> (disabled).</summary>
    protected virtual ActivityWatchdogOptions? WatchdogOptions => _configuredWatchdog;

    /// <summary>Called before each attempt of <see cref="RunAsync"/>.</summary>
    /// <param name="cancellationToken">Token cancelled when the host stops or the watchdog recycles the current run.</param>
    /// <returns>A task representing initialization work.</returns>
    protected virtual Task OnStartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Main continuous execution loop for the worker.</summary>
    /// <param name="cancellationToken">Token cancelled when the host stops or the watchdog recycles the current run.</param>
    /// <returns>A task that completes when the worker stops normally or is cancelled.</returns>
    protected abstract Task RunAsync(CancellationToken cancellationToken);

    /// <summary>Called when the current run is stopping (on graceful shutdown, normal completion, recycle, or failure cleanup).</summary>
    /// <param name="cancellationToken">Token for bounded cleanup.</param>
    /// <returns>A task representing cleanup work.</returns>
    protected virtual Task OnStoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Called when the activity watchdog detects that no activity has been reported for <paramref name="inactiveFor"/>.</summary>
    /// <param name="inactiveFor">Elapsed time since the last recorded activity.</param>
    /// <param name="cancellationToken">Token for the current run.</param>
    /// <returns>A task representing any custom inactivity handling.</returns>
    protected virtual Task OnInactiveAsync(TimeSpan inactiveFor, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    protected override void LogDisabled()
    {
        Logger.LogInformation("Continuous worker {Worker} is disabled", WorkerName);
    }

    private protected override void OnBeforeResumedHook()
    {
        Interlocked.Exchange(ref _lastActivityUtcTicks, Context.Time.GetUtcNow().UtcTicks);
    }

    private protected override WorkerState GetResumedState() =>
        IsManualOrWatchdogDegraded() ? WorkerState.Degraded : WorkerState.Running;

    /// <summary>Records activity for this worker, resets the inactivity watchdog, and clears watchdog-induced degradation.</summary>
    protected void ReportActivity()
    {
        var now = Context.Time.GetUtcNow();
        Interlocked.Exchange(ref _lastActivityUtcTicks, now.UtcTicks);
        Interlocked.Exchange(ref _inactivityEpisodeActive, 0);
        Context.Status.ReportActivity(WorkerName);
        ClearWatchdogDegradedIfNeeded();
    }

    /// <summary>Records a successful operation, updates activity, clears consecutive failures, and clears watchdog-induced degradation.</summary>
    protected void ReportSuccess()
    {
        var now = Context.Time.GetUtcNow();
        Interlocked.Exchange(ref _lastActivityUtcTicks, now.UtcTicks);
        Interlocked.Exchange(ref _inactivityEpisodeActive, 0);
        Context.Status.ReportSuccess(WorkerName);
        ClearWatchdogDegradedIfNeeded();
    }

    /// <summary>Marks the worker as <see cref="WorkerState.Degraded"/> with <paramref name="reason"/>.</summary>
    /// <param name="reason">Human-readable reason for degradation.</param>
    protected void SetDegraded(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        lock (StateGate)
        {
            _manualDegraded = true;
            SetStateField(WorkerState.Degraded);
        }

        Context.Status.SetState(WorkerName, WorkerState.Degraded, reason);
    }

    /// <summary>Clears any degraded status and returns the worker to <see cref="WorkerState.Running"/> if it is currently degraded.</summary>
    protected void ClearDegraded()
    {
        bool shouldRestore;
        lock (StateGate)
        {
            _manualDegraded = false;
            _watchdogDegraded = false;
            shouldRestore = State == WorkerState.Degraded;
            if (shouldRestore)
            {
                SetStateField(WorkerState.Running);
            }
        }

        if (shouldRestore)
        {
            Context.Status.SetState(WorkerName, WorkerState.Running);
        }
    }

    internal override void ApplyConfiguredInstance(ConfiguredWorkerInstanceOptions instance)
    {
        base.ApplyConfiguredInstance(instance);
        _configuredRestart = instance.HasRestart ? instance.Restart.Clone() : null;
        _configuredWatchdog = instance.HasWatchdog && instance.Watchdog.InactivityTimeout is not null
            ? instance.Watchdog.Clone()
            : null;
        _optionsResolved = true;
    }

    internal void ApplyConfiguredOptions(
        string? configuredType,
        bool? enabled,
        WorkerRestartPolicy? restart,
        ActivityWatchdogOptions? watchdog)
    {
        SetConfiguredBaseOptions(configuredType, enabled);
        _configuredRestart = restart;
        _configuredWatchdog = watchdog;
        _optionsResolved = true;
    }

    private protected override async Task RunControlledLoopCoreAsync(CancellationToken stoppingToken)
    {
        ResolveConfiguredOptionsIfNeeded();

        Context.Status.Register(WorkerName, WorkerKind.Continuous, ConfiguredType);
        if (!IsEnabled)
        {
            TransitionState(WorkerState.Disabled);
            LogDisabled();
            return;
        }

        var consecutiveRestarts = 0;
        var attempt = 0;

        while (!stoppingToken.IsCancellationRequested)
        {
            var previousState = State;
            TransitionState(WorkerState.Starting);
            if (attempt > 0)
            {
                PublishEvent(
                    WorkerStateChangeKind.Restarted,
                    previousState,
                    WorkerState.Starting,
                    reason: $"Restart attempt {attempt}");
            }

            var runStarted = Context.Time.GetUtcNow();
            Interlocked.Exchange(ref _lastActivityUtcTicks, runStarted.UtcTicks);
            Interlocked.Exchange(ref _inactivityEpisodeActive, 0);
            lock (StateGate)
            {
                _watchdogDegraded = false;
            }

            using var runCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            using var watchdogCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            SetActiveRunCts(runCts);
            var recycleRequested = 0;
            var runFinished = 0;
            Task? watchdogTask = null;

            try
            {
                var watchdog = WatchdogOptions;
                if (watchdog is { InactivityTimeout: { } timeout } && timeout > TimeSpan.Zero)
                {
                    watchdogTask = RunWatchdogAsync(
                        watchdog,
                        runCts,
                        () => Volatile.Write(ref recycleRequested, 1),
                        () => Volatile.Read(ref runFinished) != 0,
                        watchdogCts.Token);
                }

                await OnStartingAsync(runCts.Token).ConfigureAwait(false);
                if (!IsManualOrWatchdogDegraded())
                {
                    TransitionState(WorkerState.Running);
                }

                SignalRunStarted();

                await RunAsync(runCts.Token).ConfigureAwait(false);
                Volatile.Write(ref runFinished, 1);

                // Normal return without cancellation -> Stopped (no restart).
                await StopWatchdogAsync(watchdogCts, watchdogTask).ConfigureAwait(false);
                TransitionState(WorkerState.Stopping);
                await SafeOnStoppingAsync(CancellationToken.None).ConfigureAwait(false);
                TransitionState(WorkerState.Stopped);
                Logger.LogInformation("Continuous worker {Worker} completed normally", WorkerName);
                return;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                Volatile.Write(ref runFinished, 1);
                await StopWatchdogAsync(watchdogCts, watchdogTask).ConfigureAwait(false);
                TransitionState(WorkerState.Stopping);
                await SafeOnStoppingAsync(CancellationToken.None).ConfigureAwait(false);
                TransitionState(WorkerState.Stopped);
                return;
            }
            catch (OperationCanceledException) when (ConsumeControlStop())
            {
                Volatile.Write(ref runFinished, 1);
                await StopWatchdogAsync(watchdogCts, watchdogTask).ConfigureAwait(false);
                TransitionState(WorkerState.Stopping, "Stopped by controller");
                await SafeOnStoppingAsync(CancellationToken.None).ConfigureAwait(false);
                TransitionState(WorkerState.Stopped, "Stopped by controller");
                return;
            }
            catch (OperationCanceledException) when (ConsumeControlRestart())
            {
                Volatile.Write(ref runFinished, 1);
                await StopWatchdogAsync(watchdogCts, watchdogTask).ConfigureAwait(false);
                await SafeOnStoppingAsync(stoppingToken).ConfigureAwait(false);
                consecutiveRestarts = 0;
                attempt++;
                Context.Status.IncrementRestart(WorkerName);
                Logger.LogInformation("Continuous worker {Worker} restarted by controller (attempt {Attempt})", WorkerName, attempt);
            }
            catch (OperationCanceledException) when (Volatile.Read(ref recycleRequested) != 0)
            {
                Volatile.Write(ref runFinished, 1);
                await StopWatchdogAsync(watchdogCts, watchdogTask).ConfigureAwait(false);
                await SafeOnStoppingAsync(stoppingToken).ConfigureAwait(false);

                var policy = RestartPolicy ?? WorkerRestartPolicy.Default;
                var runDuration = Context.Time.GetUtcNow() - runStarted;
                if (policy.ResetAfter > TimeSpan.Zero && runDuration >= policy.ResetAfter)
                {
                    consecutiveRestarts = 0;
                }

                if (policy.MaxRestarts is { } max && consecutiveRestarts >= max)
                {
                    var prev = State;
                    MarkLoopEnding();
                    TransitionState(WorkerState.Faulted, "Restart limit reached after inactivity recycle");
                    PublishEvent(
                        WorkerStateChangeKind.PermanentlyFaulted,
                        prev,
                        WorkerState.Faulted,
                        reason: "Restart limit reached after inactivity recycle");
                    if (policy.OnExhausted == WorkerRestartExhaustedBehavior.StopHost)
                    {
                        RequestHostStop();
                    }

                    return;
                }

                consecutiveRestarts++;
                attempt++;
                Context.Status.IncrementRestart(WorkerName);
                var delay = policy.ComputeDelay(consecutiveRestarts);
                Logger.LogWarning(
                    "Continuous worker {Worker} recycled due to inactivity; restarting in {Delay} (attempt {Attempt})",
                    WorkerName,
                    delay,
                    attempt);
                PublishEvent(
                    WorkerStateChangeKind.RestartScheduled,
                    State,
                    State,
                    reason: "Inactivity recycle",
                    retryDelay: delay);

                if (!await DelayBeforeRestartAsync(delay, stoppingToken).ConfigureAwait(false))
                {
                    TransitionState(WorkerState.Stopping);
                    TransitionState(WorkerState.Stopped);
                    return;
                }
            }
            catch (Exception exception)
            {
                Volatile.Write(ref runFinished, 1);
                await StopWatchdogAsync(watchdogCts, watchdogTask).ConfigureAwait(false);
                Context.Status.ReportFailure(WorkerName, exception);
                Logger.LogError(exception, "Continuous worker {Worker} faulted", WorkerName);

                await SafeOnStoppingAsync(stoppingToken).ConfigureAwait(false);

                var policy = RestartPolicy ?? WorkerRestartPolicy.Default;
                var runDuration = Context.Time.GetUtcNow() - runStarted;
                if (policy.ResetAfter > TimeSpan.Zero && runDuration >= policy.ResetAfter)
                {
                    consecutiveRestarts = 0;
                }

                var isPermanent = exception is PermanentWorkerException
                    || (policy.IsPermanent is { } predicate && SafeEvaluatePermanent(predicate, exception));

                var exhausted = !isPermanent && policy.MaxRestarts is { } max && consecutiveRestarts >= max;
                var prev = State;
                if (isPermanent || exhausted)
                {
                    MarkLoopEnding();
                }

                TransitionState(WorkerState.Faulted, exception.Message);

                if (isPermanent || exhausted)
                {
                    var reason = isPermanent
                        ? "Permanent failure"
                        : $"Restart limit reached ({policy.MaxRestarts})";
                    Logger.LogError(
                        "Continuous worker {Worker} stopped permanently: {Reason}",
                        WorkerName,
                        reason);
                    PublishEvent(
                        WorkerStateChangeKind.PermanentlyFaulted,
                        prev,
                        WorkerState.Faulted,
                        reason: reason,
                        error: exception.Message);
                    if (policy.OnExhausted == WorkerRestartExhaustedBehavior.StopHost)
                    {
                        RequestHostStop();
                    }

                    return;
                }

                consecutiveRestarts++;
                attempt++;
                Context.Status.IncrementRestart(WorkerName);
                var delay = policy.ComputeDelay(consecutiveRestarts);
                Logger.LogWarning(
                    "Continuous worker {Worker} scheduled to restart in {Delay} (attempt {Attempt})",
                    WorkerName,
                    delay,
                    attempt);
                PublishEvent(
                    WorkerStateChangeKind.RestartScheduled,
                    prev,
                    WorkerState.Faulted,
                    reason: $"Restart attempt {attempt} scheduled",
                    error: exception.Message,
                    retryDelay: delay);

                if (!await DelayBeforeRestartAsync(delay, stoppingToken).ConfigureAwait(false))
                {
                    TransitionState(WorkerState.Stopping);
                    TransitionState(WorkerState.Stopped);
                    return;
                }
            }
        }

        TransitionState(WorkerState.Stopping);
        TransitionState(WorkerState.Stopped);
    }

    private async Task RunWatchdogAsync(
        ActivityWatchdogOptions options,
        CancellationTokenSource runCts,
        Action markRecycle,
        Func<bool> isRunFinished,
        CancellationToken cancellationToken)
    {
        var checkInterval = options.CheckInterval > TimeSpan.Zero
            ? options.CheckInterval
            : TimeSpan.FromSeconds(5);
        var timeout = options.InactivityTimeout!.Value;

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Context.Time.Delay(checkInterval, cancellationToken).ConfigureAwait(false);
                if (State == WorkerState.Paused)
                {
                    Interlocked.Exchange(ref _lastActivityUtcTicks, Context.Time.GetUtcNow().UtcTicks);
                    continue;
                }

                var lastTicks = Interlocked.Read(ref _lastActivityUtcTicks);
                var lastActivity = new DateTimeOffset(lastTicks, TimeSpan.Zero);
                var inactiveFor = Context.Time.GetUtcNow() - lastActivity;
                if (inactiveFor < timeout)
                {
                    continue;
                }

                if (Interlocked.CompareExchange(ref _inactivityEpisodeActive, 1, 0) != 0)
                {
                    continue;
                }

                var reason = $"No activity for {inactiveFor:c}";
                Logger.LogWarning(
                    "Continuous worker {Worker} inactive for {InactiveFor} (action: {Action})",
                    WorkerName,
                    inactiveFor,
                    options.Action);

                var prev = State;
                PublishEvent(
                    WorkerStateChangeKind.InactivityDetected,
                    prev,
                    prev,
                    reason: reason);

                try
                {
                    await OnInactiveAsync(inactiveFor, runCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || runCts.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception)
                {
                    Logger.LogWarning(exception, "Continuous worker {Worker} OnInactiveAsync failed", WorkerName);
                }

                if (options.Action is InactivityAction.MarkDegraded or InactivityAction.MarkDegradedAndRecycle)
                {
                    lock (StateGate)
                    {
                        _watchdogDegraded = true;
                        SetStateField(WorkerState.Degraded);
                    }

                    Context.Status.SetState(WorkerName, WorkerState.Degraded, reason);
                }

                if (options.Action is InactivityAction.Recycle or InactivityAction.MarkDegradedAndRecycle)
                {
                    markRecycle();
                    try
                    {
                        runCts.Cancel();
                    }
                    catch (ObjectDisposedException)
                    {
                        return;
                    }

                    // Monitor if RunAsync ignores cancellation.
                    try
                    {
                        await Context.Time.Delay(checkInterval, cancellationToken).ConfigureAwait(false);
                        if (!isRunFinished())
                        {
                            Logger.LogWarning(
                                "Continuous worker {Worker} did not exit after recycle cancellation; verify RunAsync observes its CancellationToken",
                                WorkerName);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        // RunAsync exited cleanly.
                    }

                    return;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Normal shutdown of watchdog task.
        }
    }

    private static async Task StopWatchdogAsync(CancellationTokenSource watchdogCts, Task? watchdogTask)
    {
        try
        {
            watchdogCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed.
        }

        if (watchdogTask is not null)
        {
            try
            {
                await watchdogTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected.
            }
        }
    }

    private async Task<bool> DelayBeforeRestartAsync(TimeSpan delay, CancellationToken stoppingToken)
    {
        if (delay <= TimeSpan.Zero)
        {
            // A controller restart requested before this point is satisfied by the next run; clear it so a
            // later terminal exit does not treat it as a new restart request.
            ConsumeControlRestart();
            return !stoppingToken.IsCancellationRequested && !ConsumeControlStop();
        }

        using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        SetDelayCts(delayCts);

        try
        {
            await Context.Time.Delay(delay, delayCts.Token).ConfigureAwait(false);
            return !stoppingToken.IsCancellationRequested;
        }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
            if (ConsumeControlStop())
            {
                return false;
            }

            if (ConsumeControlRestart())
            {
                return true;
            }

            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            ClearDelayCtsIfMatches(delayCts);
        }
    }

    private async Task SafeOnStoppingAsync(CancellationToken cancellationToken)
    {
        try
        {
            await OnStoppingAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Expected during shutdown.
        }
        catch (Exception exception)
        {
            Logger.LogWarning(exception, "Continuous worker {Worker} OnStoppingAsync failed", WorkerName);
        }
    }

    private bool SafeEvaluatePermanent(Func<Exception, bool> predicate, Exception exception)
    {
        try
        {
            return predicate(exception);
        }
        catch (Exception predicateError)
        {
            Logger.LogWarning(predicateError, "Continuous worker {Worker} IsPermanent predicate threw", WorkerName);
            return false;
        }
    }

    private void RequestHostStop()
    {
        try
        {
            using var scope = Context.Scopes.CreateScope();
            var lifetime = scope.ServiceProvider.GetService<IHostApplicationLifetime>();
            lifetime?.StopApplication();
        }
        catch (Exception exception)
        {
            Logger.LogWarning(exception, "Continuous worker {Worker} failed to request host stop", WorkerName);
        }
    }

    private protected override void ResolveConfiguredOptionsIfNeeded()
    {
        if (_optionsResolved)
        {
            return;
        }

        _optionsResolved = true;
        try
        {
            using var scope = Context.Scopes.CreateScope();
            var monitor = scope.ServiceProvider.GetService<IOptionsMonitor<ContinuousWorkerOptions>>();
            var options = monitor?.Get(WorkerName);
            if (options is { HasSection: true })
            {
                ConfiguredEnabled = options.Enabled;
                _configuredRestart = options.Restart;
                _configuredWatchdog = options.Watchdog.InactivityTimeout is not null ? options.Watchdog : null;
            }
        }
        catch (ObjectDisposedException)
        {
            // Scope factory disposed during shutdown.
        }
    }

    private void ClearWatchdogDegradedIfNeeded()
    {
        bool shouldRestore;
        lock (StateGate)
        {
            if (!_watchdogDegraded)
            {
                return;
            }

            _watchdogDegraded = false;
            shouldRestore = !_manualDegraded && State == WorkerState.Degraded;
            if (shouldRestore)
            {
                SetStateField(WorkerState.Running);
            }
        }

        if (shouldRestore)
        {
            Context.Status.SetState(WorkerName, WorkerState.Running);
        }
    }

    private bool IsManualOrWatchdogDegraded()
    {
        lock (StateGate)
        {
            return _manualDegraded || _watchdogDegraded;
        }
    }
}
