using WorkerKit.Abstractions.Pipeline;
using WorkerKit.Abstractions.Workers;
using WorkerKit.Hosting.Health;
using WorkerKit.Hosting.Pipeline;

namespace WorkerKit.Hosting.Workers;

/// <summary>
/// Common hosted foundation for all WorkerKit workers (<see cref="PeriodicWorker"/>, <see cref="ScheduledWorker"/>,
/// <see cref="QueueWorker{T}"/>, and <see cref="ContinuousWorker"/>).
/// Provides worker identity, status reporting, state transitions, two-phase ordered pipeline shutdown,
/// and cooperative runtime control (<see cref="IWorkerController"/>).
/// </summary>
public abstract class WorkerBase : BackgroundService, IPipelineShutdownParticipant, IControllableWorker
{
    private readonly string? _explicitName;
    private readonly object _stateGate = new();
    private readonly object _controlGate = new();
    private string? _configuredType;
    private bool? _configuredEnabled;
    private WorkerPipelinePhase? _configuredShutdownPhase;
    private WorkerState _state = WorkerState.Starting;
    private WorkerShutdownCoordinator? _shutdownCoordinator;
    private WorkerController? _controller;
    private int _stopInitiated;
    private CancellationToken _hostStoppingToken;
    private CancellationTokenSource? _activeRunCts;
    private CancellationTokenSource? _delayCts;
    private CancellationTokenSource? _pauseWakeCts;
    private Task? _restartedLoopTask;
    private bool _loopRunning;
    private bool _controlStopRequested;
    private bool _controlRestartRequested;
    private bool _pauseRequested;
    private TaskCompletionSource? _pausedTcs;
    private TaskCompletionSource? _resumeTcs;
    private TaskCompletionSource? _runStartedTcs;
    private TaskCompletionSource? _loopExitedTcs;
    private bool _hasRunPreviously;
    private bool _loopEnding;
    private bool _pendingStartRequested;

    /// <summary>Initializes the worker using <paramref name="context"/>.</summary>
    /// <param name="context">Shared worker infrastructure services.</param>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
    protected WorkerBase(WorkerContext context)
        : this(context, workerName: null)
    {
    }

    /// <summary>Initializes the worker using <paramref name="context"/> and an optional explicit <paramref name="workerName"/>.</summary>
    /// <param name="context">Shared worker infrastructure services.</param>
    /// <param name="workerName">Optional explicit worker name, or <see langword="null"/> when the subclass supplies <see cref="WorkerName"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
    protected WorkerBase(WorkerContext context, string? workerName)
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

    /// <summary>Stable worker name used in status snapshots, health checks, control commands, and logs.</summary>
    protected abstract string WorkerName { get; }

    /// <summary>Execution kind reported to <see cref="IWorkerStatusReporter"/>.</summary>
    internal virtual WorkerKind StatusKind => WorkerKind.Periodic;

    /// <summary>When <see langword="false"/>, the hosted loop transitions to <see cref="WorkerState.Disabled"/> and does not start. Default is <see langword="true"/>.</summary>
    protected virtual bool IsEnabled => _configuredEnabled ?? true;

    /// <summary>Declares this worker's role in two-phase ordered pipeline shutdown. Default is <see cref="WorkerPipelinePhase.None"/>.</summary>
    protected virtual WorkerPipelinePhase ShutdownPhase => WorkerPipelinePhase.None;

    /// <summary>Maximum time <see cref="IWorkerController.PauseAsync"/> waits for the worker to reach a pause checkpoint before returning <see cref="WorkerControlOutcome.Accepted"/>. Default is 5 seconds.</summary>
    protected virtual TimeSpan PauseTimeout => TimeSpan.FromSeconds(5);

    /// <summary><see langword="true"/> while this worker is in <see cref="WorkerState.Paused"/>.</summary>
    protected bool IsPaused => State == WorkerState.Paused;

    private protected string? ExplicitWorkerName => _explicitName;

    private protected string? ConfiguredType => _configuredType;

    private protected bool? ConfiguredEnabled
    {
        get => _configuredEnabled;
        set => _configuredEnabled = value;
    }

    private protected object StateGate => _stateGate;

    private protected object ControlGate => _controlGate;

    private protected virtual bool SupportsRestartAndWatchdog => false;

    string IPipelineShutdownParticipant.WorkerName => WorkerName;

    string IControllableWorker.WorkerName => WorkerName;

    WorkerPipelinePhase IPipelineShutdownParticipant.ShutdownPhase => PipelineShutdownPhase;

    internal WorkerPipelinePhase PipelineShutdownPhase => _configuredShutdownPhase ?? ShutdownPhase;

    Task IPipelineShutdownParticipant.StopInputAsync(CancellationToken cancellationToken) =>
        StopCoreAsync(cancellationToken);

    /// <inheritdoc />
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        using (var scope = Context.Scopes.CreateScope())
        {
            if (PipelineShutdownPhase != WorkerPipelinePhase.None)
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
        if (PipelineShutdownPhase == WorkerPipelinePhase.Output && _shutdownCoordinator is not null)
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

    /// <summary>Called once when <see cref="IsEnabled"/> is false. The hosted loop does not call it again.</summary>
    protected virtual void LogDisabled()
    {
        Logger.LogInformation("Worker {Worker} is disabled", WorkerName);
    }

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
    /// <see cref="WorkerState.Paused"/>, invokes <see cref="OnPausedAsync"/>, and waits until resumed or cancelled.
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
            Logger.LogWarning(exception, "Worker {Worker} OnPausedAsync failed", WorkerName);
        }

        pausedTcs?.TrySetResult();

        await resumeTask.WaitAsync(cancellationToken).ConfigureAwait(false);

        if (!cancellationToken.IsCancellationRequested)
        {
            OnBeforeResumedHook();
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
                Logger.LogWarning(exception, "Worker {Worker} OnResumedAsync failed", WorkerName);
            }

            TransitionState(GetResumedState());
        }
    }

    /// <summary>Sets or removes a diagnostic detail entry in the worker status snapshot.</summary>
    /// <param name="key">Detail key.</param>
    /// <param name="value">Detail value, or <see langword="null"/> to remove <paramref name="key"/>.</param>
    protected void SetDetail(string key, string? value)
    {
        Context.Status.SetDetail(WorkerName, key, value);
    }

    internal virtual void ApplyConfiguredInstance(ConfiguredWorkerInstanceOptions instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        _configuredType = instance.Type;
        _configuredEnabled = instance.Enabled;
        _configuredShutdownPhase = instance.ShutdownPhase;

        if (!SupportsRestartAndWatchdog && (instance.HasRestart || instance.HasWatchdog))
        {
            Logger.LogWarning(
                "Worker {Worker} ({Kind}) ignores Restart/Watchdog configuration; those options apply only to ContinuousWorker",
                WorkerName,
                StatusKind);
        }
    }

    private protected void SetConfiguredBaseOptions(string? configuredType, bool? enabled)
    {
        _configuredType = configuredType;
        _configuredEnabled = enabled;
    }

    /// <summary>
    /// Runs the controlled lifecycle loop for this worker. Subclasses implement <see cref="ExecuteWorkerAsync"/>
    /// (or override the internal supervision loop in <see cref="ContinuousWorker"/>).
    /// </summary>
    /// <param name="stoppingToken">Token cancelled when the host shuts down.</param>
    /// <returns>A task that completes when the worker stops or is disabled.</returns>
    protected sealed override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _hostStoppingToken = stoppingToken;
        return RunControlledLoopAsync(stoppingToken);
    }

    /// <summary>
    /// Executes the worker's main loop for one controlled run.
    /// Cancelled when the host stops, or when <see cref="IWorkerController.StopAsync"/> or <see cref="IWorkerController.RestartAsync"/> is called.
    /// </summary>
    /// <param name="cancellationToken">Token cancelled when this run should stop.</param>
    /// <returns>A task representing the worker run.</returns>
    protected virtual Task ExecuteWorkerAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private async Task RunControlledLoopAsync(CancellationToken stoppingToken)
    {
        lock (_controlGate)
        {
            _loopRunning = true;
            _loopEnding = false;
            // A loop restarted from the previous loop's exit already installed the exit signal that
            // a concurrent stop may be waiting on. Keep it instead of replacing it.
            if (_loopExitedTcs is null || _loopExitedTcs.Task.IsCompleted)
            {
                _loopExitedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }

        try
        {
            await RunControlledLoopCoreAsync(stoppingToken).ConfigureAwait(false);
        }
        finally
        {
            TaskCompletionSource? exited;
            lock (_controlGate)
            {
                _loopRunning = false;
                _activeRunCts = null;
                exited = _loopExitedTcs;

                // A restart or start that arrived after the loop decided to end (for example while a
                // permanently faulted ContinuousWorker was still unwinding) could not be honored by the loop.
                // Start a new loop here unless the controller asked to stop or the host is stopping.
                var hostStopping = stoppingToken.IsCancellationRequested || Volatile.Read(ref _stopInitiated) != 0;
                if ((_controlRestartRequested || _pendingStartRequested) && !_controlStopRequested && !hostStopping)
                {
                    _controlRestartRequested = false;
                    _pendingStartRequested = false;
                    _loopRunning = true;
                    _loopExitedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    _restartedLoopTask = Task.Run(() => RunControlledLoopAsync(stoppingToken), CancellationToken.None);
                }
                else
                {
                    _pendingStartRequested = false;
                }
            }

            exited?.TrySetResult();
        }
    }

    /// <summary>
    /// Marks that the controlled loop has decided to end and will not honor a later restart or start request itself.
    /// Call it immediately before publishing a terminal state such as <see cref="WorkerState.Faulted"/> and returning.
    /// </summary>
    private protected void MarkLoopEnding()
    {
        lock (_controlGate)
        {
            _loopEnding = true;
        }
    }

    private protected virtual async Task RunControlledLoopCoreAsync(CancellationToken stoppingToken)
    {
        ResolveConfiguredOptionsIfNeeded();

        Context.Status.Register(WorkerName, StatusKind, _configuredType);
        if (!IsEnabled)
        {
            TransitionState(WorkerState.Disabled);
            LogDisabled();
            return;
        }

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

            OnBeforeWorkerRun(isRestartOrStart: attempt > 0 || _hasRunPreviously);
            _hasRunPreviously = true;

            using var runCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            SetActiveRunCts(runCts);

            TransitionState(WorkerState.Running);
            SignalRunStarted();

            try
            {
                await ExecuteWorkerAsync(runCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                TransitionState(WorkerState.Stopping);
                TransitionState(WorkerState.Stopped);
                return;
            }
            catch (OperationCanceledException) when (ConsumeControlStop())
            {
                TransitionState(WorkerState.Stopping, "Stopped by controller");
                TransitionState(WorkerState.Stopped, "Stopped by controller");
                return;
            }
            catch (OperationCanceledException) when (ConsumeControlRestart())
            {
                attempt++;
                Context.Status.IncrementRestart(WorkerName);
                Logger.LogInformation("Worker {Worker} restarted by controller (attempt {Attempt})", WorkerName, attempt);
                continue;
            }

            if (stoppingToken.IsCancellationRequested)
            {
                TransitionState(WorkerState.Stopping);
                TransitionState(WorkerState.Stopped);
                return;
            }

            if (ConsumeControlStop())
            {
                TransitionState(WorkerState.Stopping, "Stopped by controller");
                TransitionState(WorkerState.Stopped, "Stopped by controller");
                return;
            }

            if (ConsumeControlRestart())
            {
                attempt++;
                Context.Status.IncrementRestart(WorkerName);
                Logger.LogInformation("Worker {Worker} restarted by controller (attempt {Attempt})", WorkerName, attempt);
                continue;
            }

            TransitionState(WorkerState.Stopping);
            TransitionState(WorkerState.Stopped);
            return;
        }

        TransitionState(WorkerState.Stopping);
        TransitionState(WorkerState.Stopped);
    }

    private protected virtual void ResolveConfiguredOptionsIfNeeded()
    {
    }

    private protected virtual void OnBeforeWorkerRun(bool isRestartOrStart)
    {
    }

    private protected virtual void OnBeforeResumedHook()
    {
    }

    private protected virtual WorkerState GetResumedState() => WorkerState.Running;

    private protected void SetActiveRunCts(CancellationTokenSource? cts)
    {
        lock (_controlGate)
        {
            _activeRunCts = cts;
        }
    }

    private protected void SetDelayCts(CancellationTokenSource? cts)
    {
        lock (_controlGate)
        {
            _delayCts = cts;
        }
    }

    private protected void ClearDelayCtsIfMatches(CancellationTokenSource cts)
    {
        lock (_controlGate)
        {
            if (ReferenceEquals(_delayCts, cts))
            {
                _delayCts = null;
            }
        }
    }

    private protected async Task<bool> DelayInterruptibleForPauseAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        if (delay <= TimeSpan.Zero)
        {
            return !Volatile.Read(ref _pauseRequested);
        }

        if (Volatile.Read(ref _pauseRequested))
        {
            return false;
        }

        using var wakeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lock (_controlGate)
        {
            if (_pauseRequested)
            {
                return false;
            }

            _pauseWakeCts = wakeCts;
        }

        try
        {
            await Context.Time.Delay(delay, wakeCts.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && Volatile.Read(ref _pauseRequested))
        {
            return false;
        }
        finally
        {
            lock (_controlGate)
            {
                if (ReferenceEquals(_pauseWakeCts, wakeCts))
                {
                    _pauseWakeCts = null;
                }
            }
        }
    }

    private protected async Task<(bool Completed, TResult? Result)> RunInterruptibleForPauseAsync<TResult>(
        Func<CancellationToken, Task<TResult>> operation,
        CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _pauseRequested))
        {
            return (false, default);
        }

        using var wakeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lock (_controlGate)
        {
            if (_pauseRequested)
            {
                return (false, default);
            }

            _pauseWakeCts = wakeCts;
        }

        try
        {
            var result = await operation(wakeCts.Token).ConfigureAwait(false);
            return (true, result);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && Volatile.Read(ref _pauseRequested))
        {
            return (false, default);
        }
        finally
        {
            lock (_controlGate)
            {
                if (ReferenceEquals(_pauseWakeCts, wakeCts))
                {
                    _pauseWakeCts = null;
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
        CancellationTokenSource? wakeCts;
        lock (_controlGate)
        {
            _pauseRequested = true;
            _pausedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _resumeTcs ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            pausedTcs = _pausedTcs;
            wakeCts = _pauseWakeCts;
        }

        CancelSafe(wakeCts);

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
            if (wasRunning && _loopEnding)
            {
                // The loop is unwinding after a terminal exit and will not observe the request.
                // RunControlledLoopAsync starts a new loop when this one finishes.
                _pendingStartRequested = true;
                runCts = null;
                delayCts = null;
            }
            else if (wasRunning)
            {
                _controlRestartRequested = true;
            }
            else
            {
                Context.Status.IncrementRestart(WorkerName);
                _restartedLoopTask = Task.Run(() => RunControlledLoopAsync(_hostStoppingToken), CancellationToken.None);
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
        var stopAfterLoopEnd = false;
        lock (_controlGate)
        {
            if (!_loopRunning)
            {
                TransitionState(WorkerState.Stopped, "Stopped by controller");
                return new WorkerControlResult(WorkerName, WorkerControlAction.Stop, WorkerControlOutcome.Applied, WorkerState.Stopped);
            }

            if (_loopEnding)
            {
                // The loop is already ending on its own (for example permanently faulted). Do not cancel it;
                // wait for it to exit, then report Stopped like a stop issued after the loop has exited.
                _pendingStartRequested = false;
                stopAfterLoopEnd = true;
                exitedTask = _loopExitedTcs?.Task;
                runCts = null;
                delayCts = null;
            }
            else
            {
                _controlStopRequested = true;
                _controlRestartRequested = false;
                exitedTask = _loopExitedTcs?.Task;
                runCts = _activeRunCts;
                delayCts = _delayCts;
            }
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

        if (stopAfterLoopEnd)
        {
            TransitionState(WorkerState.Stopped, "Stopped by controller");
            return new WorkerControlResult(WorkerName, WorkerControlAction.Stop, WorkerControlOutcome.Applied, WorkerState.Stopped);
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
            if (_loopRunning && !_loopEnding)
            {
                var current = State;
                return new WorkerControlResult(
                    WorkerName,
                    WorkerControlAction.Start,
                    WorkerControlOutcome.InvalidState,
                    current,
                    $"Worker is already active (state: '{current}').");
            }

            if (_loopRunning)
            {
                // The loop is unwinding after a terminal exit. Start a new loop once it has finished.
                _pendingStartRequested = true;
            }

            _controlStopRequested = false;
            _controlRestartRequested = false;
            startedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _runStartedTcs = startedTcs;
            if (!_loopRunning)
            {
                _restartedLoopTask = Task.Run(() => RunControlledLoopAsync(_hostStoppingToken), CancellationToken.None);
            }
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

    private protected void SignalRunStarted()
    {
        TaskCompletionSource? tcs;
        lock (_controlGate)
        {
            tcs = _runStartedTcs;
            _runStartedTcs = null;
        }

        tcs?.TrySetResult();
    }

    private protected bool ConsumeControlStop()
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

    private protected bool ConsumeControlRestart()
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
        CancellationTokenSource? wakeCts;
        lock (_controlGate)
        {
            _pauseRequested = false;
            resumeTcs = _resumeTcs;
            pausedTcs = _pausedTcs;
            wakeCts = _pauseWakeCts;
            _resumeTcs = null;
            _pausedTcs = null;
        }

        CancelSafe(wakeCts);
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

    private protected void SetStateField(WorkerState state)
    {
        lock (_stateGate)
        {
            _state = state;
        }
    }

    private protected void TransitionState(WorkerState state, string? reason = null)
    {
        lock (_stateGate)
        {
            _state = state;
        }

        Context.Status.SetState(WorkerName, state, reason);
    }

    private protected void PublishEvent(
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
