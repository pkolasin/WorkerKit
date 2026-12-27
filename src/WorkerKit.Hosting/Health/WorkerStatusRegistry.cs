using System.Diagnostics.CodeAnalysis;
using System.Threading.Channels;
using WorkerKit.Abstractions.Security;
using WorkerKit.Abstractions.Workers;

namespace WorkerKit.Hosting.Health;

/// <summary>
/// Thread-safe in-memory implementation of <see cref="IWorkerStatusRegistry"/> and <see cref="IWorkerStatusReporter"/>.
/// Redacts error messages, reasons, and detail values via <see cref="IRedactor"/> and delivers
/// <see cref="WorkerStateChangedEvent"/> notifications asynchronously through a bounded channel so slow or failing observers never block workers.
/// </summary>
public sealed class WorkerStatusRegistry : IWorkerStatusRegistry, IWorkerStatusReporter, IAsyncDisposable, IDisposable
{
    private const int ObserverChannelCapacity = 256;

    private readonly TimeProvider _time;
    private readonly IRedactor? _redactor;
    private readonly IWorkerStateObserver[] _observers;
    private readonly ILogger<WorkerStatusRegistry>? _logger;
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly Channel<WorkerStateChangedEvent>? _channel;
    private readonly CancellationTokenSource? _dispatchCts;
    private readonly Task? _dispatchTask;
    private int _disposed;

    /// <summary>Creates a new status registry.</summary>
    /// <param name="time">Clock used for state transition, activity, and success timestamps.</param>
    /// <param name="redactor">Optional redactor applied to error messages, reasons, and detail values.</param>
    /// <param name="observers">Optional state observers notified asynchronously on lifecycle events.</param>
    /// <param name="logger">Optional logger receiving warnings when an observer throws.</param>
    /// <exception cref="ArgumentNullException"><paramref name="time"/> is null.</exception>
    public WorkerStatusRegistry(
        TimeProvider time,
        IRedactor? redactor = null,
        IEnumerable<IWorkerStateObserver>? observers = null,
        ILogger<WorkerStatusRegistry>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(time);
        _time = time;
        _redactor = redactor;
        _observers = observers is null ? [] : [.. observers];
        _logger = logger;

        if (_observers.Length > 0)
        {
            _channel = Channel.CreateBounded<WorkerStateChangedEvent>(new BoundedChannelOptions(ObserverChannelCapacity)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = false,
            });
            _dispatchCts = new CancellationTokenSource();
            _dispatchTask = Task.Run(() => DispatchLoopAsync(_channel.Reader, _dispatchCts.Token));
        }
    }

    /// <inheritdoc />
    public void Register(string workerName, WorkerKind kind, string? type = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workerName);
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            if (!_entries.TryGetValue(workerName, out var entry))
            {
                _entries[workerName] = new Entry(workerName, kind, type, WorkerState.Starting, now);
            }
            else
            {
                entry.Kind = kind;
                entry.Type = type;
            }
        }
    }

    /// <inheritdoc />
    public void SetState(string workerName, WorkerState state, string? reason = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workerName);
        var now = _time.GetUtcNow();
        var redactedReason = Redact(reason);
        WorkerStateChangedEvent? evt = null;

        lock (_gate)
        {
            if (!_entries.TryGetValue(workerName, out var entry))
            {
                entry = new Entry(workerName, WorkerKind.Continuous, null, state, now);
                _entries[workerName] = entry;
                evt = new WorkerStateChangedEvent(
                    workerName,
                    entry.Kind,
                    entry.Type,
                    WorkerStateChangeKind.StateChanged,
                    state,
                    state,
                    now,
                    Reason: redactedReason,
                    Error: entry.LastError,
                    RestartCount: entry.RestartCount);
            }
            else if (entry.State != state)
            {
                var previous = entry.State;
                entry.State = state;
                entry.Since = now;
                evt = new WorkerStateChangedEvent(
                    workerName,
                    entry.Kind,
                    entry.Type,
                    WorkerStateChangeKind.StateChanged,
                    previous,
                    state,
                    now,
                    Reason: redactedReason,
                    Error: entry.LastError,
                    RestartCount: entry.RestartCount);
            }
        }

        if (evt is not null)
        {
            EnqueueEvent(evt);
        }
    }

    /// <inheritdoc />
    public void ReportActivity(string workerName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workerName);
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            if (_entries.TryGetValue(workerName, out var entry))
            {
                entry.LastActivity = now;
            }
        }
    }

    /// <inheritdoc />
    public void ReportSuccess(string workerName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workerName);
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            if (_entries.TryGetValue(workerName, out var entry))
            {
                entry.LastActivity = now;
                entry.LastSuccess = now;
                entry.ConsecutiveFailures = 0;
                entry.LastError = null;
            }
        }
    }

    /// <inheritdoc />
    public void ReportFailure(string workerName, Exception exception)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workerName);
        ArgumentNullException.ThrowIfNull(exception);
        var now = _time.GetUtcNow();
        var redactedError = Redact(exception.Message);
        lock (_gate)
        {
            if (_entries.TryGetValue(workerName, out var entry))
            {
                entry.LastActivity = now;
                entry.ConsecutiveFailures++;
                entry.LastError = redactedError;
            }
        }
    }

    /// <inheritdoc />
    public void SetDetail(string workerName, string key, string? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workerName);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var redactedValue = value is null ? null : Redact(value);
        lock (_gate)
        {
            if (!_entries.TryGetValue(workerName, out var entry))
            {
                return;
            }

            if (redactedValue is null)
            {
                entry.Details.Remove(key);
            }
            else
            {
                entry.Details[key] = redactedValue;
            }
        }
    }

    /// <inheritdoc />
    public void IncrementRestart(string workerName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workerName);
        lock (_gate)
        {
            if (_entries.TryGetValue(workerName, out var entry))
            {
                entry.RestartCount++;
            }
        }
    }

    /// <inheritdoc />
    public void Unregister(string workerName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workerName);
        lock (_gate)
        {
            _entries.Remove(workerName);
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<WorkerStatusSnapshot> Snapshot()
    {
        lock (_gate)
        {
            if (_entries.Count == 0)
            {
                return [];
            }

            var list = new List<WorkerStatusSnapshot>(_entries.Count);
            foreach (var entry in _entries.Values)
            {
                list.Add(entry.ToSnapshot());
            }

            list.Sort(static (a, b) => StringComparer.Ordinal.Compare(a.Name, b.Name));
            return list;
        }
    }

    /// <inheritdoc />
    public bool TryGet(string workerName, [NotNullWhen(true)] out WorkerStatusSnapshot? snapshot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workerName);
        lock (_gate)
        {
            if (_entries.TryGetValue(workerName, out var entry))
            {
                snapshot = entry.ToSnapshot();
                return true;
            }

            snapshot = null;
            return false;
        }
    }

    internal void PublishEvent(
        string workerName,
        WorkerStateChangeKind changeKind,
        WorkerState previousState,
        WorkerState currentState,
        string? reason = null,
        string? error = null,
        TimeSpan? retryDelay = null)
    {
        if (_channel is null)
        {
            return;
        }

        var now = _time.GetUtcNow();
        WorkerKind kind;
        string? type;
        int restartCount;
        string? effectiveError;
        lock (_gate)
        {
            if (_entries.TryGetValue(workerName, out var entry))
            {
                kind = entry.Kind;
                type = entry.Type;
                restartCount = entry.RestartCount;
                effectiveError = error is not null ? Redact(error) : entry.LastError;
            }
            else
            {
                kind = WorkerKind.Continuous;
                type = null;
                restartCount = 0;
                effectiveError = Redact(error);
            }
        }

        EnqueueEvent(new WorkerStateChangedEvent(
            workerName,
            kind,
            type,
            changeKind,
            previousState,
            currentState,
            now,
            Reason: Redact(reason),
            Error: effectiveError,
            RestartCount: restartCount,
            RetryDelay: retryDelay));
    }

    internal void ResetRestarts(string workerName)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(workerName, out var entry))
            {
                entry.RestartCount = 0;
            }
        }
    }

    /// <summary>Stops the observer dispatch loop after draining pending events.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _channel?.Writer.TryComplete();
        if (_dispatchTask is not null)
        {
            try
            {
                await _dispatchTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                _dispatchCts?.Cancel();
            }
            catch (OperationCanceledException)
            {
                // Expected during shutdown.
            }
        }

        _dispatchCts?.Dispose();
    }

    /// <summary>Stops the observer dispatch loop.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _channel?.Writer.TryComplete();
        _dispatchCts?.Cancel();
        _dispatchCts?.Dispose();
    }

    private void EnqueueEvent(WorkerStateChangedEvent evt)
    {
        if (_channel is null || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        _channel.Writer.TryWrite(evt);
    }

    private async Task DispatchLoopAsync(ChannelReader<WorkerStateChangedEvent> reader, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var evt in reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                foreach (var observer in _observers)
                {
                    try
                    {
                        await observer.OnStateChangedAsync(evt, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (Exception exception)
                    {
                        _logger?.LogWarning(
                            exception,
                            "Worker state observer {Observer} failed while handling {ChangeKind} for worker {Worker}",
                            observer.GetType().Name,
                            evt.ChangeKind,
                            evt.WorkerName);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Expected on shutdown.
        }
    }

    private string? Redact(string? text)
    {
        if (string.IsNullOrEmpty(text) || _redactor is null)
        {
            return text;
        }

        return _redactor.Redact(text);
    }

    private sealed class Entry
    {
        public Entry(string name, WorkerKind kind, string? type, WorkerState state, DateTimeOffset since)
        {
            Name = name;
            Kind = kind;
            Type = type;
            State = state;
            Since = since;
        }

        public string Name { get; }
        public WorkerKind Kind { get; set; }
        public string? Type { get; set; }
        public WorkerState State { get; set; }
        public DateTimeOffset Since { get; set; }
        public DateTimeOffset? LastActivity { get; set; }
        public DateTimeOffset? LastSuccess { get; set; }
        public string? LastError { get; set; }
        public int RestartCount { get; set; }
        public int ConsecutiveFailures { get; set; }
        public Dictionary<string, string> Details { get; } = new(StringComparer.Ordinal);

        public WorkerStatusSnapshot ToSnapshot() => new(
            Name,
            Kind,
            Type,
            State,
            Since,
            LastActivity,
            LastSuccess,
            LastError,
            RestartCount,
            ConsecutiveFailures,
            new Dictionary<string, string>(Details, StringComparer.Ordinal));
    }
}
