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
public abstract class ScheduledWorker : BackgroundService, IWorkerIterations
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

    /// <summary>Stores <paramref name="context"/> and creates <see cref="Logger"/> for the concrete worker type.</summary>
    /// <param name="context">Scopes, heartbeat, observer, logger factory, telemetry, and clock.</param>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
    protected ScheduledWorker(WorkerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        Context = context;
        _scopes = context.Scopes;
        _heartbeat = context.Heartbeat;
        _observer = context.Observer;
        Logger = context.CreateLogger(GetType());
    }

    /// <summary><see cref="WorkerContext"/> passed to the constructor. The hosted loop delays on <see cref="WorkerContext.Time"/>.</summary>
    protected WorkerContext Context { get; }

    /// <summary>Logger whose category is the concrete worker type.</summary>
    protected ILogger Logger { get; }

    /// <summary>Stable name used in health output, for example <c>nightly-export</c>.</summary>
    protected abstract string WorkerName { get; }

    /// <summary>Cron schedule that decides when the hosted loop runs. Read on every wait and when the heartbeat is registered.</summary>
    protected abstract CronSchedule Schedule { get; }

    /// <summary>
    /// When false, the hosted loop logs once and returns. It does not register a heartbeat,
    /// so health stays as it is for the other workers. The default is true.
    /// <see cref="RunIterationAsync"/> ignores this switch.
    /// </summary>
    /// <remarks>
    /// The default value is <see langword="true"/>. A false value logs once through <see cref="LogDisabled"/> and skips
    /// <see cref="OnStartingAsync"/>. <see cref="RunIterationAsync"/> still runs the worker.
    /// </remarks>
    protected virtual bool IsEnabled => true;

    /// <summary>
    /// When true, the hosted loop runs the first iteration immediately and then waits for later occurrences.
    /// The default is false, which waits for the next occurrence before the first iteration.
    /// <see cref="RunIterationAsync"/> ignores this switch and runs immediately.
    /// </summary>
    protected virtual bool RunOnStartup => false;

    /// <summary>Called once when <see cref="IsEnabled"/> is false. The hosted loop does not call it again.</summary>
    protected virtual void LogDisabled()
    {
        Logger.LogInformation("Worker {Worker} is disabled", WorkerName);
    }

    /// <summary>
    /// Runs once before the first iteration of this instance, from the hosted loop or from
    /// <see cref="RunIterationAsync"/>. A later call does not run it again.
    /// The hosted loop skips it when <see cref="IsEnabled"/> is false.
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
    /// Does not wait for <see cref="Schedule"/> and does not consult <see cref="IsEnabled"/>: a disabled worker still runs here.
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
            Context.Status.ReportSuccess(WorkerName);
            Context.Status.SetState(WorkerName, WorkerState.Running);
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
            Context.Status.ReportFailure(WorkerName, exception);
            Context.Status.SetState(WorkerName, WorkerState.Degraded, exception.Message);
            Logger.LogError(exception, "Worker {Worker} iteration failed and will be retried", WorkerName);
            return new WorkerIterationResult(WorkerName, WorkerIterationStatus.Failed, 0, exception);
        }
    }

    /// <summary>
    /// When <see cref="IsEnabled"/> is false, calls <see cref="LogDisabled"/> once and returns without registering a heartbeat.
    /// Otherwise registers the heartbeat, optionally runs once when <see cref="RunOnStartup"/> is true,
    /// and then repeats <see cref="RunIterationAsync"/> at each later <see cref="Schedule"/> occurrence until
    /// <paramref name="stoppingToken"/> is cancelled.
    /// </summary>
    /// <param name="stoppingToken">Stops the loop. Cancellation during an iteration abandons that iteration and ends the loop. Cancellation during a wait ends the loop.</param>
    /// <returns>A task that completes when the worker is disabled or the host stops it.</returns>
    /// <exception cref="InvalidOperationException"><see cref="Schedule"/> has no next occurrence when the heartbeat is first registered.</exception>
    /// <remarks>
    /// After an iteration, the next wait starts strictly after the occurrence that just ran, so one instant does not fire twice.
    /// A wait longer than <see cref="MaxWaitSlice"/> is split and recomputed against <see cref="WorkerContext.Time"/>.
    /// </remarks>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!IsEnabled)
        {
            LogDisabled();
            return;
        }

        try
        {
            await RunLoopAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task RunLoopAsync(CancellationToken stoppingToken)
    {
        EnsureRegistered();

        DateTimeOffset? lastOccurrence = null;
        if (RunOnStartup)
        {
            var result = await RunIterationAsync(stoppingToken).ConfigureAwait(false);
            if (result.Status == WorkerIterationStatus.Abandoned)
            {
                return;
            }

            lastOccurrence = Context.Time.GetUtcNow();
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            var due = NextDue(lastOccurrence);
            try
            {
                await WaitUntilAsync(due, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            var iteration = await RunIterationAsync(stoppingToken).ConfigureAwait(false);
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

    private async Task WaitUntilAsync(DateTimeOffset due, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var now = Context.Time.GetUtcNow();
            var remaining = due - now;
            if (remaining <= TimeSpan.Zero)
            {
                return;
            }

            var slice = remaining > MaxWaitSlice ? MaxWaitSlice : remaining;
            await Context.Time.Delay(slice, stoppingToken).ConfigureAwait(false);
        }

        stoppingToken.ThrowIfCancellationRequested();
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
        Context.Status.Register(WorkerName, WorkerKind.Scheduled);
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
