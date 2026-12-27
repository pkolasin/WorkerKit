namespace WorkerKit.Abstractions.Workers;

/// <summary>Result returned by <see cref="IWorkerStatusReader.ReadAsync"/>.</summary>
public sealed class WorkerStatusReadResult
{
    /// <summary>Creates a read result describing the outcome of reading worker status.</summary>
    /// <param name="kind">How the read turned out.</param>
    /// <param name="document">Parsed status document, or <see langword="null"/> when missing or unreadable.</param>
    /// <param name="age">Age of the document timestamp, or <see cref="TimeSpan.Zero"/> when unavailable.</param>
    /// <param name="staleAfter">Staleness threshold used to evaluate the document, or <see cref="TimeSpan.Zero"/> when not applicable.</param>
    /// <param name="message">Human-readable summary message.</param>
    /// <param name="exitCode">Process exit code corresponding to the outcome.</param>
    public WorkerStatusReadResult(
        WorkerStatusReadKind kind,
        WorkerStatusDocument? document,
        TimeSpan age,
        TimeSpan staleAfter,
        string message,
        int exitCode)
    {
        ArgumentNullException.ThrowIfNull(message);
        Kind = kind;
        Document = document;
        Age = age;
        StaleAfter = staleAfter;
        Message = message;
        ExitCode = exitCode;
    }

    /// <summary>How the read turned out.</summary>
    public WorkerStatusReadKind Kind { get; }

    /// <summary>Parsed document, or <see langword="null"/> when missing or unreadable.</summary>
    public WorkerStatusDocument? Document { get; }

    /// <summary>Age of <see cref="WorkerStatusDocument.Timestamp"/>. Zero when unavailable or in the future.</summary>
    public TimeSpan Age { get; }

    /// <summary>Age past which the document is considered stale. Zero when not evaluated.</summary>
    public TimeSpan StaleAfter { get; }

    /// <summary>Human-readable summary suitable for CLI or MCP output.</summary>
    public string Message { get; }

    /// <summary>Process exit code (0 = Healthy/Degraded, 1 = Unhealthy, 2 = Missing, 3 = Stale, 4 = Unreadable).</summary>
    public int ExitCode { get; }
}
