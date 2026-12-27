using WorkerKit.Abstractions.Pipeline;
using WorkerKit.Abstractions.Workers;
using WorkerKit.Hosting.Health;
using WorkerKit.Hosting.Pipeline;

namespace WorkerKit.Hosting.Workers;

/// <summary>
/// Base class for long-running continuous workers (such as network listeners, serial/socket loops, or stream consumers)
/// with isolated supervision, exponential backoff with jitter, permanent failure handling, status reporting, and an optional inactivity watchdog.
/// </summary>
public abstract class ContinuousWorker : BackgroundService, IPipelineShutdownParticipant
{
    private readonly string? _explicitName;
    private readonly object _stateGate = new();
    private string? _configuredType;
    private bool? _configuredEnabled;
    private WorkerRestartPolicy? _configuredRestart;
    private ActivityWatchdogOptions? _configuredWatchdog;
    private bool _optionsResolved;
    private long _lastActivityUtcTicks;
    private bool _manualDegraded;
    private bool _watchdogDegraded;
    private int _inactivityEpisodeActive;
    private WorkerState _state = WorkerState.Starting;
    private WorkerShutdownCoordinator? _shutdownCoordinator;
    private int _stopInitiated;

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
    {
        ArgumentNullException.ThrowIfNull(context);
        Context = context;
        _explicitName = string.IsNullOrWhiteSpace(workerName) ? null : workerName;
        Logger = context.CreateLogger(GetType());
    }

    /// <summary>Shared worker services passed to the constructor.</summary>
    protected WorkerContext Context { get; }

    /// <summary>Logger whose category is the concrete worker type.</summary>
    protected ILogger Logger { get; }

    /// <summary>Current lifecycle state of this worker.</summary>
    public WorkerState State
    {
        get
        {
            lock (_stateGate)
            {
                return _state;
            }
        }
    }

    /// <summary>Stable worker name used in status snapshots, health checks, and logs.</summary>
    protected virtual string WorkerName => _explicitName ?? GetType().Name;

    /// <summary>When <see langword="false"/>, the worker transitions to <see cref="WorkerState.Disabled"/> and does not start. Default is <see langword="true"/>.</summary>
    protected virtual bool IsEnabled => _configuredEnabled ?? true;

    /// <summary>Supervision restart policy. Default is <see cref="WorkerRestartPolicy.Default"/>.</summary>
    protected virtual WorkerRestartPolicy RestartPolicy => _configuredRestart ?? WorkerRestartPolicy.Default;

    /// <summary>Optional inactivity watchdog configuration. Default is <see langword="null"/> (disabled).</summary>
    protected virtual ActivityWatchdogOptions? WatchdogOptions => _configuredWatchdog;

    /// <summary>Declares this worker's role in two-phase ordered pipeline shutdown. Default is <see cref="WorkerPipelinePhase.None"/>.</summary>
    protected virtual WorkerPipelinePhase ShutdownPhase => WorkerPipelinePhase.None;

    string IPipelineShutdownParticipant.WorkerName => WorkerName;

    WorkerPipelinePhase IPipelineShutdownParticipant.ShutdownPhase => ShutdownPhase;

    internal WorkerPipelinePhase PipelineShutdownPhase => ShutdownPhase;

    Task IPipelineShutdownParticipant.StopInputAsync(CancellationToken cancellationToken) =>
        StopCoreAsync(cancellationToken);

    /// <inheritdoc />
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        if (ShutdownPhase != WorkerPipelinePhase.None)
        {
            using var scope = Context.Scopes.CreateScope();
            _shutdownCoordinator = scope.ServiceProvider.GetService<WorkerShutdownCoordinator>();
            _shutdownCoordinator?.RegisterParticipant(this);
        }

        return base.StartAsync(cancellationToken);
    }

    /// <inheritdoc />
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        if (ShutdownPhase == WorkerPipelinePhase.Output && _shutdownCoordinator is not null)
        {
            await _shutdownCoordinator.WaitForOutputsAllowedAsync(cancellationToken).ConfigureAwait(false);
        }

        await StopCoreAsync(cancellationToken).ConfigureAwait(false);
    }

    private Task StopCoreAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _stopInitiated, 1) != 0)
        {
            return Task.CompletedTask;
        }

        return base.StopAsync(cancellationToken);
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        _shutdownCoordinator?.UnregisterParticipant(this);
        base.Dispose();
    }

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

    /// <summary>Sets or removes a diagnostic detail entry in the worker status snapshot.</summary>
    /// <param name="key">Detail key.</param>
    /// <param name="value">Detail value, or <see langword="null"/> to remove <paramref name="key"/>.</param>
    protected void SetDetail(string key, string? value)
    {
        Context.Status.SetDetail(WorkerName, key, value);
    }

    /// <summary>Marks the worker as <see cref="WorkerState.Degraded"/> with <paramref name="reason"/>.</summary>
    /// <param name="reason">Human-readable reason for degradation.</param>
    protected void SetDegraded(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        lock (_stateGate)
        {
            _manualDegraded = true;
            _state = WorkerState.Degraded;
        }

        Context.Status.SetState(WorkerName, WorkerState.Degraded, reason);
    }

    /// <summary>Clears any degraded status and returns the worker to <see cref="WorkerState.Running"/> if it is currently degraded.</summary>
    protected void ClearDegraded()
    {
        bool shouldRestore;
        lock (_stateGate)
        {
            _manualDegraded = false;
            _watchdogDegraded = false;
            shouldRestore = _state == WorkerState.Degraded;
            if (shouldRestore)
            {
                _state = WorkerState.Running;
            }
        }

        if (shouldRestore)
        {
            Context.Status.SetState(WorkerName, WorkerState.Running);
        }
    }

    internal void ApplyConfiguredOptions(
        string? configuredType,
        bool? enabled,
        WorkerRestartPolicy? restart,
        ActivityWatchdogOptions? watchdog)
    {
        _configuredType = configuredType;
        _configuredEnabled = enabled;
        _configuredRestart = restart;
        _configuredWatchdog = watchdog;
        _optionsResolved = true;
    }

    /// <summary>
    /// Supervises <see cref="RunAsync"/> with restart backoff, permanent error handling, and optional inactivity watchdog.
    /// Exceptions thrown by the worker are caught and never crash the host.
    /// </summary>
    /// <param name="stoppingToken">Token cancelled when the host shuts down.</param>
    /// <returns>A task that completes when the worker stops normally, is disabled, reaches a terminal fault, or the host stops.</returns>
    protected sealed override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        ResolveConfiguredOptionsIfNeeded();

        Context.Status.Register(WorkerName, WorkerKind.Continuous, _configuredType);
        if (!IsEnabled)
        {
            TransitionState(WorkerState.Disabled);
            Logger.LogInformation("Continuous worker {Worker} is disabled", WorkerName);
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
            lock (_stateGate)
            {
                _watchdogDegraded = false;
            }

            using var runCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            using var watchdogCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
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
                    lock (_stateGate)
                    {
                        _watchdogDegraded = true;
                        _state = WorkerState.Degraded;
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
            return !stoppingToken.IsCancellationRequested;
        }

        try
        {
            await Context.Time.Delay(delay, stoppingToken).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return false;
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

    private void ResolveConfiguredOptionsIfNeeded()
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
                _configuredEnabled = options.Enabled;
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
        lock (_stateGate)
        {
            if (!_watchdogDegraded)
            {
                return;
            }

            _watchdogDegraded = false;
            shouldRestore = !_manualDegraded && _state == WorkerState.Degraded;
            if (shouldRestore)
            {
                _state = WorkerState.Running;
            }
        }

        if (shouldRestore)
        {
            Context.Status.SetState(WorkerName, WorkerState.Running);
        }
    }

    private bool IsManualOrWatchdogDegraded()
    {
        lock (_stateGate)
        {
            return _manualDegraded || _watchdogDegraded;
        }
    }

    private void TransitionState(WorkerState state, string? reason = null)
    {
        lock (_stateGate)
        {
            _state = state;
        }

        Context.Status.SetState(WorkerName, state, reason);
    }

    private void PublishEvent(
        WorkerStateChangeKind changeKind,
        WorkerState previousState,
        WorkerState currentState,
        string? reason = null,
        string? error = null,
        TimeSpan? retryDelay = null)
    {
        if (Context.Status is WorkerStatusRegistry registry)
        {
            registry.PublishEvent(WorkerName, changeKind, previousState, currentState, reason, error, retryDelay);
        }
    }
}
