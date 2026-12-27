using WorkerKit.Abstractions.Pipeline;

namespace WorkerKit.Hosting.Pipeline;

/// <summary>
/// Thread-safe bounded in-memory ring buffer implementing <see cref="IMessageDeadLetterSink{T}"/>.
/// </summary>
/// <typeparam name="T">Payload type.</typeparam>
public sealed class InMemoryDeadLetterSink<T> : IMessageDeadLetterSink<T>
{
    private readonly object _gate = new();
    private readonly Queue<DeadLetterEntry<T>> _entries;

    /// <summary>Creates an in-memory dead-letter sink with the given maximum entry capacity.</summary>
    /// <param name="capacity">Maximum entries retained; oldest entries are evicted when exceeded. Zero discards entries.</param>
    public InMemoryDeadLetterSink(int capacity = 100)
    {
        if (capacity < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), "Dead-letter capacity must not be negative.");
        }

        Capacity = capacity;
        _entries = new Queue<DeadLetterEntry<T>>(Math.Min(capacity, 64));
    }

    /// <summary>Maximum number of entries retained.</summary>
    public int Capacity { get; }

    /// <summary>Current number of stored dead-letter entries.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    /// <inheritdoc />
    public ValueTask DeadLetterAsync(DeadLetterEntry<T> entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (Capacity == 0)
        {
            return ValueTask.CompletedTask;
        }

        lock (_gate)
        {
            if (_entries.Count >= Capacity)
            {
                _entries.Dequeue();
            }

            _entries.Enqueue(entry);
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>Returns a point-in-time snapshot of retained dead-letter entries from oldest to newest.</summary>
    /// <returns>A snapshot list of dead-letter entries.</returns>
    public IReadOnlyList<DeadLetterEntry<T>> Snapshot()
    {
        lock (_gate)
        {
            return _entries.Count == 0 ? [] : _entries.ToArray();
        }
    }
}
