using WorkerKit.Abstractions.Pipeline;
using WorkerKit.Abstractions.Queues;

namespace WorkerKit.Hosting.Pipeline;

internal interface IPipelineShutdownParticipant
{
    string WorkerName { get; }

    WorkerPipelinePhase ShutdownPhase { get; }

    Task StopInputAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Default implementation of <see cref="IWorkerShutdownCoordinator"/> that hooks both <see cref="IHostedService"/>
/// and <see cref="IHostApplicationLifetime.ApplicationStopping"/> so two-phase shutdown works even when
/// <c>HostOptions.ServicesStopConcurrently</c> is enabled.
/// </summary>
public sealed class WorkerShutdownCoordinator : IWorkerShutdownCoordinator, IHostedService, IDisposable
{
    private sealed record QueueEntry(string Name, Action? Complete, Func<CancellationToken, Task<long>> GetPendingAsync);

    private readonly IOptionsMonitor<WorkerShutdownOptions> _options;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly ILogger<WorkerShutdownCoordinator> _logger;
    private readonly object _gate = new();
    private readonly List<QueueEntry> _queues = [];
    private readonly List<IPipelineShutdownParticipant> _participants = [];
    private readonly TaskCompletionSource _allowOutputStop = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private CancellationTokenRegistration _stoppingRegistration;
    private Task? _shutdownTask;
    private volatile WorkerShutdownStage _stage = WorkerShutdownStage.Running;
    private volatile bool _inputsStopped;
    private volatile bool _drainCompleted;

    /// <summary>Creates a new shutdown coordinator.</summary>
    public WorkerShutdownCoordinator(
        IOptionsMonitor<WorkerShutdownOptions> options,
        IHostApplicationLifetime lifetime,
        ILogger<WorkerShutdownCoordinator> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(lifetime);
        ArgumentNullException.ThrowIfNull(logger);
        _options = options;
        _lifetime = lifetime;
        _logger = logger;
    }

    /// <inheritdoc />
    public WorkerShutdownStage Stage => _stage;

    /// <inheritdoc />
    public bool InputsStopped => _inputsStopped;

    /// <inheritdoc />
    public bool DrainCompleted => _drainCompleted;

    /// <inheritdoc />
    public void RegisterQueue<T>(IBoundedMessageQueue<T> queue)
    {
        ArgumentNullException.ThrowIfNull(queue);
        lock (_gate)
        {
            _queues.Add(new QueueEntry(
                queue.Name,
                queue.Complete,
                _ => Task.FromResult((long)queue.Count)));
        }
    }

    /// <inheritdoc />
    public void RegisterQueue<T>(IWorkQueue<T> queue)
    {
        ArgumentNullException.ThrowIfNull(queue);
        var name = queue is IQueuePendingSource pending ? pending.Name : queue.GetType().Name;
        lock (_gate)
        {
            _queues.Add(new QueueEntry(
                name,
                Complete: null,
                async ct => (await queue.GetPendingCountAsync(ct).ConfigureAwait(false)) ?? 0L));
        }
    }

    internal void RegisterParticipant(IPipelineShutdownParticipant participant)
    {
        ArgumentNullException.ThrowIfNull(participant);
        lock (_gate)
        {
            if (!_participants.Contains(participant))
            {
                _participants.Add(participant);
            }
        }
    }

    internal void UnregisterParticipant(IPipelineShutdownParticipant participant)
    {
        ArgumentNullException.ThrowIfNull(participant);
        lock (_gate)
        {
            _participants.Remove(participant);
        }
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _stoppingRegistration = _lifetime.ApplicationStopping.Register(() =>
        {
            _ = EnsureShutdownStartedAsync(CancellationToken.None);
        });
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await EnsureShutdownStartedAsync(cancellationToken).ConfigureAwait(false);
        _stage = WorkerShutdownStage.Stopped;
    }

    internal async Task WaitForOutputsAllowedAsync(CancellationToken cancellationToken)
    {
        _ = EnsureShutdownStartedAsync(cancellationToken);
        if (_allowOutputStop.Task.IsCompleted)
        {
            return;
        }

        try
        {
            await _allowOutputStop.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Host stop token expired; allow output worker to terminate now.
        }
    }

    internal Task EnsureShutdownStartedAsync(CancellationToken cancellationToken)
    {
        Task task;
        lock (_gate)
        {
            _shutdownTask ??= RunShutdownSequenceAsync(cancellationToken);
            task = _shutdownTask;
        }

        return task;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _stoppingRegistration.Dispose();
    }

    private async Task RunShutdownSequenceAsync(CancellationToken hostStopToken)
    {
        var opts = _options.CurrentValue;
        try
        {
            // Phase 1: Stop Input workers
            _stage = WorkerShutdownStage.StoppingInputs;
            List<IPipelineShutdownParticipant> inputs;
            lock (_gate)
            {
                inputs = _participants.Where(static p => p.ShutdownPhase == WorkerPipelinePhase.Input).ToList();
            }

            if (inputs.Count > 0)
            {
                _logger.LogInformation("Pipeline shutdown: stopping {Count} input worker(s) (timeout {Timeout})", inputs.Count, opts.InputStopTimeout);
                using var inputCts = CancellationTokenSource.CreateLinkedTokenSource(hostStopToken);
                inputCts.CancelAfter(opts.InputStopTimeout);

                var stopTasks = new List<Task>(inputs.Count);
                foreach (var input in inputs)
                {
                    stopTasks.Add(StopInputSafeAsync(input, inputCts.Token));
                }

                try
                {
                    await Task.WhenAll(stopTasks).WaitAsync(inputCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    _logger.LogWarning("Pipeline shutdown: input stop timed out after {Timeout}", opts.InputStopTimeout);
                }
            }

            _inputsStopped = true;

            // Phase 2: Complete and drain queues
            _stage = WorkerShutdownStage.Draining;
            List<QueueEntry> queues;
            lock (_gate)
            {
                queues = [.. _queues];
            }

            foreach (var queue in queues)
            {
                try
                {
                    queue.Complete?.Invoke();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Pipeline shutdown: failed to complete queue {Queue}", queue.Name);
                }
            }

            if (queues.Count == 0)
            {
                _drainCompleted = true;
            }
            else if (opts.ShutdownDrainTimeout == TimeSpan.Zero)
            {
                _drainCompleted = await AllQueuesEmptyAsync(queues, hostStopToken).ConfigureAwait(false);
            }
            else
            {
                _logger.LogInformation("Pipeline shutdown: draining {Count} queue(s) (timeout {Timeout})", queues.Count, opts.ShutdownDrainTimeout);
                using var drainCts = CancellationTokenSource.CreateLinkedTokenSource(hostStopToken);
                drainCts.CancelAfter(opts.ShutdownDrainTimeout);

                while (!drainCts.IsCancellationRequested)
                {
                    if (await AllQueuesEmptyAsync(queues, drainCts.Token).ConfigureAwait(false))
                    {
                        _drainCompleted = true;
                        _logger.LogInformation("Pipeline shutdown: all queues drained");
                        break;
                    }

                    try
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(25), drainCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }

                if (!_drainCompleted)
                {
                    _logger.LogWarning("Pipeline shutdown: drain timed out after {Timeout}", opts.ShutdownDrainTimeout);
                }
            }

            // Phase 3: Allow Output workers to stop
            _stage = WorkerShutdownStage.StoppingOutputs;
        }
        finally
        {
            _allowOutputStop.TrySetResult();
        }
    }

    private async Task StopInputSafeAsync(IPipelineShutdownParticipant input, CancellationToken cancellationToken)
    {
        try
        {
            await input.StopInputAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected on timeout.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Pipeline shutdown: input worker {Worker} failed while stopping", input.WorkerName);
        }
    }

    private async Task<bool> AllQueuesEmptyAsync(List<QueueEntry> queues, CancellationToken cancellationToken)
    {
        for (var i = 0; i < queues.Count; i++)
        {
            try
            {
                var pending = await queues[i].GetPendingAsync(cancellationToken).ConfigureAwait(false);
                if (pending > 0)
                {
                    return false;
                }
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Pipeline shutdown: failed to inspect pending count for queue {Queue}", queues[i].Name);
                return false;
            }
        }

        return true;
    }
}
