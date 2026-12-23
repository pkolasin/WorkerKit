namespace WorkerKit.Hosting.Cli;

/// <summary>
/// Per-host, reference-counted implementation of <see cref="IConsoleLogControl"/>.
/// </summary>
internal sealed class ConsoleLogControl : IConsoleLogControl
{
    private int _depth;

    public ConsoleLogControl(bool initiallySuppressed = false)
    {
        _depth = initiallySuppressed ? 1 : 0;
    }

    public bool IsSuppressed => Volatile.Read(ref _depth) > 0;

    public IDisposable Suppress()
    {
        Interlocked.Increment(ref _depth);
        return new Lease(this);
    }

    private void Release()
    {
        Interlocked.Decrement(ref _depth);
    }

    private sealed class Lease(ConsoleLogControl owner) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.Release();
            }
        }
    }
}
