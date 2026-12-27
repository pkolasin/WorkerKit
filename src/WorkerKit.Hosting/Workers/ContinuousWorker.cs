using WorkerKit.Abstractions.Pipeline;
using WorkerKit.Abstractions.Workers;
using WorkerKit.Hosting.Health;
using WorkerKit.Hosting.Pipeline;

namespace WorkerKit.Hosting.Workers;

/// <summary>
/// Base class for long-running continuous workers (such as network listeners, serial/socket loops, or stream consumers)
/// with isolated supervision, exponential backoff with jitter, permanent failure handling, status reporting, and an optional inactivity watchdog.
/// </summary>
public abstract class ContinuousWorker : BackgroundService, IPipelineShutdownParticipant, IControllableWorker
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
    private WorkerController? _controller;
    private int _stopInitiated;
    private readonly object _controlGate = new();
    private CancellationToken _hostStoppingToken;
    private CancellationTokenSource? _activeRunCts;
    private CancellationTokenSource? _delayCts;
    private Task? _restartedLoopTask;
    private bool _loopRunning;
    private bool _controlStopRequested;
    private bool _controlRestartRequested;
    private bool _pauseRequested;
    private TaskCompletionSource? _pausedTcs;
    private TaskCompletionSource? _resumeTcs;
    private TaskCompletionSource? _runStartedTcs;
    private TaskCompletionSource? _loopExitedTcs;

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

    string IControllableWorker.WorkerName => WorkerName;

    WorkerPipelinePhase IPipelineShutdownParticipant.ShutdownPhase => ShutdownPhase;

    internal WorkerPipelinePhase PipelineShutdownPhase => ShutdownPhase;

    Task IPipelineShutdownParticipant.StopInputAsync(CancellationToken cancellationToken) =>
        StopCoreAsync(cancellationToken);

    /// <inheritdoc />
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        using (var scope = Context.Scopes.CreateScope())
        {
            if (ShutdownPhase != WorkerPipelinePhase.None)
            {
                _shutdownCoordinator = scope.ServiceProvider.GetService<WorkerShutdownCoordinator>();
                _shutdownCoordinator?.RegisterParticipant(this);
            }

            _controller = scope.ServiceProvider.GetService<WorkerController>();
            _controller?.Register(this);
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

    private async Task StopCoreAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _stopInitiated, 1) != 0)
        {
            return;
        }

        ReleasePauseForTermination();
        await base.StopAsync(cancellationToken).ConfigureAwait(false);

        Task? restarted;
        lock (_controlGate)
        {
            restarted = _restartedLoopTask;
        }

        if (restarted is not null)
        {
            try
            {
                await restarted.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Host stop timeout expired.
            }
        }
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        _controller?.Unregister(this);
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

    /// <summary>Maximum time <see cref="IWorkerController.PauseAsync"/> waits for the worker to reach <see cref="WaitIfPausedAsync"/> before returning <see cref="WorkerControlOutcome.Accepted"/>. Default is 5 seconds.</summary>
    protected virtual TimeSpan PauseTimeout => TimeSpan.FromSeconds(5);

    /// <summary>Called when the worker enters <see cref="WorkerState.Paused"/> inside <see cref="WaitIfPausedAsync"/>.</summary>
    /// <param name="cancellationToken">Token for the current run.</param>
    /// <returns>A value task representing pause hook work.</returns>
    protected virtual ValueTask OnPausedAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;

    /// <summary>Called when the worker leaves <see cref="WorkerState.Paused"/> after <see cref="IWorkerController.ResumeAsync"/>.</summary>
    /// <param name="cancellationToken">Token for the current run.</param>
    /// <returns>A value task representing resume hook work.</returns>
    protected virtual ValueTask OnResumedAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;

    /// <summary>
    /// Cooperative pause checkpoint. Returns immediately when no pause is requested; otherwise transitions to
    /// <see cref="WorkerState.Paused"/>, pauses the inactivity watchdog, and waits until resumed or cancelled.
    /// </summary>
    /// <param name="cancellationToken">Token for the current run.</param>
    /// <returns>A value task that completes when execution may continue.</returns>
    protected ValueTask WaitIfPausedAsync(CancellationToken cancellationToken)
    {
        if (!Volatile.Read(ref _pauseRequested))
        {
            return ValueTask.CompletedTask;
        }

        return WaitIfPausedSlowAsync(cancellationToken);
    }

    private async ValueTask WaitIfPausedSlowAsync(CancellationToken cancellationToken)
    {
        Task resumeTask;
        TaskCompletionSource? pausedTcs;
        lock (_controlGate)
        {
            if (!_pauseRequested)
            {
                return;
            }

            _resumeTcs ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            resumeTask = _resumeTcs.Task;
            pausedTcs = _pausedTcs;
        }

        TransitionState(WorkerState.Paused, "Paused by controller");
        try
        {
            await OnPausedAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            pausedTcs?.TrySetResult();
            throw;
        }
        catch (Exception exception)
        {
            Logger.LogWarning(exception, "Continuous worker {Worker} OnPausedAsync failed", WorkerName);
        }

        pausedTcs?.TrySetResult();

        await resumeTask.WaitAsync(cancellationToken).ConfigureAwait(false);

        if (!cancellationToken.IsCancellationRequested)
        {
            Interlocked.Exchange(ref _lastActivityUtcTicks, Context.Time.GetUtcNow().UtcTicks);
            try
            {
                await OnResumedAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                Logger.LogWarning(exception, "Continuous worker {Worker} OnResumedAsync failed", WorkerName);
            }

            var targetState = IsManualOrWatchdogDegraded() ? WorkerState.Degraded : WorkerState.Running;
            TransitionState(targetState);
        }
    }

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
    protected sealed override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _hostStoppingToken = stoppingToken;
        return RunSupervisionLoopAsync(stoppingToken);
    }

    private async Task RunSupervisionLoopAsync(CancellationToken stoppingToken)
    {
        lock (_controlGate)
        {
            _loopRunning = true;
            _loopExitedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        try
        {
            await RunSupervisionLoopCoreAsync(stoppingToken).ConfigureAwait(false);
        }
        finally
        {
            TaskCompletionSource? exited;
            lock (_controlGate)
            {
                _loopRunning = false;
                _activeRunCts = null;
                exited = _loopExitedTcs;
            }

            exited?.TrySetResult();
        }
    }

    private async Task RunSupervisionLoopCoreAsync(CancellationToken stoppingToken)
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
            lock (_controlGate)
            {
                _activeRunCts = runCts;
            }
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
            return !stoppingToken.IsCancellationRequested && !ConsumeControlStop();
        }

        using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        lock (_controlGate)
        {
            _delayCts = delayCts;
        }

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
            lock (_controlGate)
            {
                if (ReferenceEquals(_delayCts, delayCts))
                {
                    _delayCts = null;
                }
            }
        }
    }

    async Task<WorkerControlResult> IControllableWorker.ControlAsync(
        WorkerControlAction action,
        CancellationToken cancellationToken)
    {
        ResolveConfiguredOptionsIfNeeded();
        if (_hostStoppingToken.IsCancellationRequested || Volatile.Read(ref _stopInitiated) != 0)
        {
            return new WorkerControlResult(
                WorkerName,
                action,
                WorkerControlOutcome.Unavailable,
                State,
                "Host is stopping.");
        }

        return action switch
        {
            WorkerControlAction.Pause => await ControlPauseAsync(cancellationToken).ConfigureAwait(false),
            WorkerControlAction.Resume => ControlResume(),
            WorkerControlAction.Restart => await ControlRestartAsync(cancellationToken).ConfigureAwait(false),
            WorkerControlAction.Stop => await ControlStopAsync(cancellationToken).ConfigureAwait(false),
            WorkerControlAction.Start => await ControlStartAsync(cancellationToken).ConfigureAwait(false),
            _ => new WorkerControlResult(WorkerName, action, WorkerControlOutcome.NotSupported, State, $"Unknown action '{action}'."),
        };
    }

    private async Task<WorkerControlResult> ControlPauseAsync(CancellationToken cancellationToken)
    {
        var current = State;
        if (current == WorkerState.Paused)
        {
            return new WorkerControlResult(WorkerName, WorkerControlAction.Pause, WorkerControlOutcome.Applied, current);
        }

        if (current is not (WorkerState.Running or WorkerState.Degraded))
        {
            return new WorkerControlResult(
                WorkerName,
                WorkerControlAction.Pause,
                WorkerControlOutcome.InvalidState,
                current,
                $"Cannot pause worker in state '{current}'.");
        }

        TaskCompletionSource pausedTcs;
        lock (_controlGate)
        {
            _pauseRequested = true;
            _pausedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _resumeTcs ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            pausedTcs = _pausedTcs;
        }

        var timeout = PauseTimeout > TimeSpan.Zero ? PauseTimeout : TimeSpan.FromSeconds(5);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        try
        {
            await pausedTcs.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
            return new WorkerControlResult(WorkerName, WorkerControlAction.Pause, WorkerControlOutcome.Applied, State);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new WorkerControlResult(
                WorkerName,
                WorkerControlAction.Pause,
                WorkerControlOutcome.Accepted,
                State,
                "Pause requested; worker has not reached a pause checkpoint yet.");
        }
    }

    private WorkerControlResult ControlResume()
    {
        TaskCompletionSource? resumeTcs;
        lock (_controlGate)
        {
            if (!_pauseRequested && State != WorkerState.Paused)
            {
                var current = State;
                return new WorkerControlResult(
                    WorkerName,
                    WorkerControlAction.Resume,
                    WorkerControlOutcome.InvalidState,
                    current,
                    $"Worker is not paused (current state: '{current}').");
            }

            _pauseRequested = false;
            resumeTcs = _resumeTcs;
            _resumeTcs = null;
            _pausedTcs = null;
        }

        resumeTcs?.TrySetResult();
        return new WorkerControlResult(
            WorkerName,
            WorkerControlAction.Resume,
            WorkerControlOutcome.Applied,
            State == WorkerState.Paused ? WorkerState.Running : State);
    }

    private async Task<WorkerControlResult> ControlRestartAsync(CancellationToken cancellationToken)
    {
        if (!IsEnabled)
        {
            return new WorkerControlResult(
                WorkerName,
                WorkerControlAction.Restart,
                WorkerControlOutcome.InvalidState,
                State,
                "Worker is disabled.");
        }

        ReleasePauseForTermination();

        TaskCompletionSource startedTcs;
        bool wasRunning;
        CancellationTokenSource? runCts;
        CancellationTokenSource? delayCts;
        lock (_controlGate)
        {
            startedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _runStartedTcs = startedTcs;
            _controlStopRequested = false;
            wasRunning = _loopRunning;
            runCts = _activeRunCts;
            delayCts = _delayCts;
            if (wasRunning)
            {
                _controlRestartRequested = true;
            }
            else
            {
                Context.Status.IncrementRestart(WorkerName);
                _restartedLoopTask = Task.Run(() => RunSupervisionLoopAsync(_hostStoppingToken), CancellationToken.None);
            }
        }

        if (wasRunning)
        {
            CancelSafe(delayCts);
            CancelSafe(runCts);
        }

        try
        {
            await startedTcs.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
            return new WorkerControlResult(WorkerName, WorkerControlAction.Restart, WorkerControlOutcome.Applied, State);
        }
        catch (TimeoutException)
        {
            return new WorkerControlResult(
                WorkerName,
                WorkerControlAction.Restart,
                WorkerControlOutcome.TimedOut,
                State,
                "Timed out waiting for worker to restart.");
        }
    }

    private async Task<WorkerControlResult> ControlStopAsync(CancellationToken cancellationToken)
    {
        var current = State;
        if (current == WorkerState.Disabled)
        {
            return new WorkerControlResult(
                WorkerName,
                WorkerControlAction.Stop,
                WorkerControlOutcome.InvalidState,
                current,
                "Worker is disabled.");
        }

        if (current == WorkerState.Stopped)
        {
            return new WorkerControlResult(WorkerName, WorkerControlAction.Stop, WorkerControlOutcome.Applied, current);
        }

        ReleasePauseForTermination();

        Task? exitedTask;
        CancellationTokenSource? runCts;
        CancellationTokenSource? delayCts;
        lock (_controlGate)
        {
            if (!_loopRunning)
            {
                TransitionState(WorkerState.Stopped, "Stopped by controller");
                return new WorkerControlResult(WorkerName, WorkerControlAction.Stop, WorkerControlOutcome.Applied, WorkerState.Stopped);
            }

            _controlStopRequested = true;
            _controlRestartRequested = false;
            exitedTask = _loopExitedTcs?.Task;
            runCts = _activeRunCts;
            delayCts = _delayCts;
        }

        CancelSafe(delayCts);
        CancelSafe(runCts);

        if (exitedTask is not null)
        {
            try
            {
                await exitedTask.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                return new WorkerControlResult(
                    WorkerName,
                    WorkerControlAction.Stop,
                    WorkerControlOutcome.TimedOut,
                    State,
                    "Timed out waiting for worker to stop.");
            }
        }

        return new WorkerControlResult(WorkerName, WorkerControlAction.Stop, WorkerControlOutcome.Applied, State);
    }

    private async Task<WorkerControlResult> ControlStartAsync(CancellationToken cancellationToken)
    {
        if (!IsEnabled)
        {
            return new WorkerControlResult(
                WorkerName,
                WorkerControlAction.Start,
                WorkerControlOutcome.InvalidState,
                State,
                "Worker is disabled.");
        }

        TaskCompletionSource startedTcs;
        lock (_controlGate)
        {
            if (_loopRunning)
            {
                var current = State;
                return new WorkerControlResult(
                    WorkerName,
                    WorkerControlAction.Start,
                    WorkerControlOutcome.InvalidState,
                    current,
                    $"Worker is already active (state: '{current}').");
            }

            _controlStopRequested = false;
            _controlRestartRequested = false;
            startedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _runStartedTcs = startedTcs;
            _restartedLoopTask = Task.Run(() => RunSupervisionLoopAsync(_hostStoppingToken), CancellationToken.None);
        }

        try
        {
            await startedTcs.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
            return new WorkerControlResult(WorkerName, WorkerControlAction.Start, WorkerControlOutcome.Applied, State);
        }
        catch (TimeoutException)
        {
            return new WorkerControlResult(
                WorkerName,
                WorkerControlAction.Start,
                WorkerControlOutcome.TimedOut,
                State,
                "Timed out waiting for worker to start.");
        }
    }

    private void SignalRunStarted()
    {
        TaskCompletionSource? tcs;
        lock (_controlGate)
        {
            tcs = _runStartedTcs;
            _runStartedTcs = null;
        }

        tcs?.TrySetResult();
    }

    private bool ConsumeControlStop()
    {
        lock (_controlGate)
        {
            if (!_controlStopRequested)
            {
                return false;
            }

            _controlStopRequested = false;
            return true;
        }
    }

    private bool ConsumeControlRestart()
    {
        lock (_controlGate)
        {
            if (!_controlRestartRequested)
            {
                return false;
            }

            _controlRestartRequested = false;
            return true;
        }
    }

    private void ReleasePauseForTermination()
    {
        TaskCompletionSource? resumeTcs;
        TaskCompletionSource? pausedTcs;
        lock (_controlGate)
        {
            _pauseRequested = false;
            resumeTcs = _resumeTcs;
            pausedTcs = _pausedTcs;
            _resumeTcs = null;
            _pausedTcs = null;
        }

        resumeTcs?.TrySetResult();
        pausedTcs?.TrySetCanceled();
    }

    private static void CancelSafe(CancellationTokenSource? cts)
    {
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed.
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
