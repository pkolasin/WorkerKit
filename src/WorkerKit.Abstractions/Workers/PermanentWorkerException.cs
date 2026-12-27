namespace WorkerKit.Abstractions.Workers;

/// <summary>
/// Signals that a continuous worker encountered a non-recoverable failure and must not be restarted by the supervisor.
/// </summary>
public sealed class PermanentWorkerException : Exception
{
    /// <summary>Creates a permanent worker exception with a message and an optional inner exception.</summary>
    /// <param name="message">Description of why the worker cannot recover.</param>
    /// <param name="innerException">Exception that caused this failure, or <see langword="null"/>.</param>
    public PermanentWorkerException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
