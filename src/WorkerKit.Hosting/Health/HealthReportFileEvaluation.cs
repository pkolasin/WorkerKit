namespace WorkerKit.Hosting.Health;

/// <summary>Result of reading <c>health.json</c> and deciding whether it is fresh.</summary>
public sealed class HealthReportFileEvaluation
{
    internal HealthReportFileEvaluation(
        HealthReportFileKind kind,
        HealthReportFileDocument? document,
        TimeSpan age,
        TimeSpan staleAfter,
        string message,
        int exitCode)
    {
        Kind = kind;
        Document = document;
        Age = age;
        StaleAfter = staleAfter;
        Message = message;
        ExitCode = exitCode;
    }

    /// <summary>How the read turned out.</summary>
    public HealthReportFileKind Kind { get; }

    /// <summary>Parsed document. Null when the file is missing or unreadable.</summary>
    public HealthReportFileDocument? Document { get; }

    /// <summary>Age of <see cref="HealthReportFileDocument.Timestamp"/>. Zero when the timestamp is in the future or missing.</summary>
    public TimeSpan Age { get; }

    /// <summary>Age past which the file is stale. Zero when the file was not read.</summary>
    public TimeSpan StaleAfter { get; }

    /// <summary>Sentence a command or resource can show.</summary>
    public string Message { get; }

    /// <summary>Process exit code from <see cref="HealthExitCodes"/>.</summary>
    public int ExitCode { get; }
}
