namespace WorkerKit.Hosting.Logging;

/// <summary>
/// Where the active file writer stores logs. The built-in provider registers one implementation.
/// A later logging package can register its own before <c>AddWorkerFileLogging</c> runs and the built-in provider stays out.
/// </summary>
public interface ILogFileLocation
{
    /// <summary>Writer name <c>check-config</c> prints for the built-in file provider. The value is <c>built-in</c>.</summary>
    public const string BuiltInWriter = "built-in";

    /// <summary>True when a rolling log file is configured and the log-tail resource should be listed.</summary>
    bool IsEnabled { get; }

    /// <summary>Directory that holds the log files. Relative paths have already been rooted at the instance directory.</summary>
    string Directory { get; }

    /// <summary>
    /// Regular expression matched against a file name, not a full path.
    /// The built-in provider matches <c>worker-YYYYMMDD.json</c> and <c>worker-YYYYMMDD_001.json</c> for the configured path.
    /// </summary>
    string FilePattern { get; }

    /// <summary>
    /// Stable writer name. The built-in provider returns <see cref="BuiltInWriter"/>.
    /// <c>check-config</c> prints <c>none</c> when <see cref="IsEnabled"/> is false.
    /// </summary>
    string Writer { get; }
}
