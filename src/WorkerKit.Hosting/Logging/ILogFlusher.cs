namespace WorkerKit.Hosting.Logging;

/// <summary>
/// Flushes one log writer. The host resolves every registration and calls <see cref="Flush"/>
/// before a short command returns, and each writer also flushes when it is disposed.
/// </summary>
public interface ILogFlusher
{
    /// <summary>
    /// Writes buffered entries and returns when they have been handed to the destination.
    /// A failure is reported by the writer and does not escape this method.
    /// </summary>
    void Flush();
}
