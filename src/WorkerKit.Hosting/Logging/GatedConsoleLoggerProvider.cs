using Microsoft.Extensions.Logging;
using WorkerKit.Hosting.Cli;

namespace WorkerKit.Hosting.Logging;

/// <summary>
/// Wraps the registered console <see cref="ILoggerProvider"/> so console log output is suppressed
/// whenever <see cref="IConsoleLogControl.IsSuppressed"/> is true.
/// </summary>
internal sealed class GatedConsoleLoggerProvider : ILoggerProvider, ISupportExternalScope
{
    private readonly ILoggerProvider _inner;
    private readonly IConsoleLogControl _control;

    public GatedConsoleLoggerProvider(ILoggerProvider inner, IConsoleLogControl control)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _control = control ?? throw new ArgumentNullException(nameof(control));
    }

    public ILogger CreateLogger(string categoryName)
        => new GatedLogger(_inner.CreateLogger(categoryName), _control);

    public void SetScopeProvider(IExternalScopeProvider scopeProvider)
    {
        if (_inner is ISupportExternalScope supportExternalScope)
        {
            supportExternalScope.SetScopeProvider(scopeProvider);
        }
    }

    public void Dispose() => _inner.Dispose();

    private sealed class GatedLogger(ILogger inner, IConsoleLogControl control) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
            => inner.BeginScope(state);

        public bool IsEnabled(LogLevel logLevel)
            => !control.IsSuppressed && inner.IsEnabled(logLevel);

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (control.IsSuppressed)
            {
                return;
            }

            inner.Log(logLevel, eventId, state, exception, formatter);
        }
    }
}
