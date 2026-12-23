namespace WorkerKit.Hosting.Cli;

/// <summary>
/// Controls runtime suppression of console log output for the current host instance.
/// File logging (<c>LogFile</c>) and OpenTelemetry (<c>OTLP</c>) log export remain active while console logging is suppressed.
/// </summary>
public interface IConsoleLogControl
{
    /// <summary>
    /// True while console log output is currently suppressed for this host.
    /// </summary>
    bool IsSuppressed { get; }

    /// <summary>
    /// Suppresses console log output for this host until the returned handle is disposed.
    /// Nested calls are reference-counted, and disposing a handle more than once is safe.
    /// </summary>
    /// <returns>A disposable handle that releases one level of suppression.</returns>
    IDisposable Suppress();
}
