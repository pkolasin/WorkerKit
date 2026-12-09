namespace WorkerKit.Abstractions.Commands;

/// <summary>
/// AsyncLocal output for the current command invocation. Singleton handlers keep one
/// <see cref="ICommandOutput"/> and write into whichever scope is active on the calling flow.
/// </summary>
public static class CommandOutputScope
{
    private static readonly AsyncLocal<State?> Ambient = new();

    /// <summary>Output bound to the current async flow, or null when no scope is active.</summary>
    public static ICommandOutput? Current => Ambient.Value?.Output;

    /// <summary>True when the current scope was opened for JSON. False when no scope is active.</summary>
    public static bool IsJson => Ambient.Value?.Json ?? false;

    /// <summary>
    /// Redactor for the current scope. The getter is null when no scope is active.
    /// The setter does nothing when no scope is active.
    /// </summary>
    public static WorkerKit.Abstractions.Security.IRedactor? Redactor
    {
        get => Ambient.Value?.Redactor;
        set
        {
            if (Ambient.Value is { } state)
            {
                state.Redactor = value;
            }
        }
    }

    /// <summary>
    /// Binds <paramref name="output"/> to the current async flow until the returned value is disposed.
    /// Dispose restores the scope that was active before this call.
    /// </summary>
    /// <param name="output">Writer for this invocation. Its <see cref="ICommandOutput.IsJson"/> is read before the scope becomes current.</param>
    /// <returns>A value that restores the previous scope.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="output"/> is null.</exception>
    public static IDisposable Begin(ICommandOutput output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var state = new State(output, output.IsJson, Ambient.Value);
        Ambient.Value = state;
        return new Pop(state);
    }

    private sealed class State
    {
        public State(ICommandOutput output, bool json, State? previous)
        {
            Output = output;
            Json = json;
            Previous = previous;
        }

        public ICommandOutput Output { get; }

        public bool Json { get; }

        public State? Previous { get; }

        public WorkerKit.Abstractions.Security.IRedactor? Redactor { get; set; }
    }

    private sealed class Pop : IDisposable
    {
        private readonly State _state;
        private bool _disposed;

        public Pop(State state)
        {
            _state = state;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (ReferenceEquals(Ambient.Value, _state))
            {
                Ambient.Value = _state.Previous;
            }
        }
    }
}
