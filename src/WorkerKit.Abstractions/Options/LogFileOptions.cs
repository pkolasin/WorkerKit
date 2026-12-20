using System.ComponentModel.DataAnnotations;

namespace WorkerKit.Abstractions.Options;

/// <summary>Rolling log file for one instance.</summary>
public sealed class LogFileOptions
{
    /// <summary>Configuration section name. The value is <c>LogFile</c>.</summary>
    public const string SectionName = "LogFile";

    /// <summary>
    /// Rolling file path. Relative paths are resolved against the instance directory, not the content root or the process working directory.
    /// </summary>
    /// <remarks>The initializer is <c>logs/worker-.json</c>. <see cref="RequiredAttribute"/> marks the value required.</remarks>
    [Required(ErrorMessage = "LogFile:Path is required.")]
    public string Path { get; set; } = "logs/worker-.json";

    /// <summary>Number of rolling log files to retain.</summary>
    /// <remarks>The initializer is <c>14</c>. <see cref="RangeAttribute"/> allows 1 through 365.</remarks>
    [Range(1, 365, ErrorMessage = "LogFile:RetainedFileCount must be between 1 and 365.")]
    public int RetainedFileCount { get; set; } = 14;

    /// <summary>How often the log file is flushed, in seconds.</summary>
    /// <remarks>The initializer is <c>1</c>. <see cref="RangeAttribute"/> allows 1 through 3600.</remarks>
    [Range(1, 3_600, ErrorMessage = "LogFile:FlushIntervalSeconds must be between 1 and 3600.")]
    public int FlushIntervalSeconds { get; set; } = 1;

    /// <summary>
    /// When <see langword="false"/>, the host does not write a rolling log file.
    /// The log-tail MCP resource is omitted in that case.
    /// </summary>
    /// <remarks>The initializer is <see langword="true"/>.</remarks>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Which processes append to the file. <c>All</c> writes from <c>run</c>, CLI commands, and <c>mcp serve</c>.
    /// <c>Run</c> writes only from <c>run</c>. The comparison ignores case.
    /// </summary>
    /// <remarks>The initializer is <c>All</c>.</remarks>
    public string Scope { get; set; } = "All";

    /// <summary>
    /// When <see langword="true"/>, each file line is passed through <c>IRedactor</c> before it is queued.
    /// The log-tail resource redacts again when it reads.
    /// </summary>
    /// <remarks>The initializer is <see langword="false"/>.</remarks>
    public bool Redact { get; set; }

    /// <summary>
    /// Maximum size of one log file, in megabytes. Zero disables the limit.
    /// A file that reaches the limit rolls to <c>worker-YYYYMMDD_001.json</c>, then <c>_002</c>, and so on.
    /// </summary>
    /// <remarks>The initializer is <c>0</c>. <see cref="RangeAttribute"/> allows 0 through 1048576.</remarks>
    [Range(0, 1_048_576, ErrorMessage = "LogFile:FileSizeLimitMB must be between 0 and 1048576.")]
    public int FileSizeLimitMB { get; set; }

    /// <summary>
    /// Maximum total size of this provider's log files, in megabytes. Zero disables the limit.
    /// When the total is over the limit, the oldest matching files are deleted. The file currently being written is kept.
    /// </summary>
    /// <remarks>The initializer is <c>0</c>. <see cref="RangeAttribute"/> allows 0 through 1048576.</remarks>
    [Range(0, 1_048_576, ErrorMessage = "LogFile:DirectorySizeLimitMB must be between 0 and 1048576.")]
    public int DirectorySizeLimitMB { get; set; }

    /// <summary>Maximum number of log lines waiting to be written. A full queue drops new lines.</summary>
    /// <remarks>The initializer is <c>10000</c>. <see cref="RangeAttribute"/> allows 1 through 1000000.</remarks>
    [Range(1, 1_000_000, ErrorMessage = "LogFile:QueueCapacity must be between 1 and 1000000.")]
    public int QueueCapacity { get; set; } = 10_000;
}
