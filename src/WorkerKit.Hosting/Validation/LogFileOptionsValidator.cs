using WorkerKit.Abstractions.Options;

namespace WorkerKit.Hosting.Validation;

/// <summary>Checks <see cref="LogFileOptions.Scope"/>.</summary>
public sealed class LogFileOptionsValidator : IValidateOptions<LogFileOptions>
{
    /// <summary>
    /// Succeeds when <see cref="LogFileOptions.Scope"/> is <c>All</c> or <c>Run</c>. The comparison ignores case.
    /// Required and range annotations are checked with the same messages as data-annotation validation.
    /// </summary>
    /// <param name="name">Named-options name. This validator does not use it.</param>
    /// <param name="options">Options to check.</param>
    /// <returns>Success, or a failure that names <c>LogFile:Scope</c> or another log-file setting.</returns>
    public ValidateOptionsResult Validate(string? name, LogFileOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();
        DataAnnotationFailures.Required(
            failures,
            nameof(LogFileOptions),
            nameof(LogFileOptions.Path),
            options.Path,
            "LogFile:Path is required.");
        DataAnnotationFailures.Range(
            failures,
            nameof(LogFileOptions),
            nameof(LogFileOptions.RetainedFileCount),
            options.RetainedFileCount,
            1,
            365,
            "LogFile:RetainedFileCount must be between 1 and 365.");
        DataAnnotationFailures.Range(
            failures,
            nameof(LogFileOptions),
            nameof(LogFileOptions.FlushIntervalSeconds),
            options.FlushIntervalSeconds,
            1,
            3_600,
            "LogFile:FlushIntervalSeconds must be between 1 and 3600.");
        DataAnnotationFailures.Range(
            failures,
            nameof(LogFileOptions),
            nameof(LogFileOptions.FileSizeLimitMB),
            options.FileSizeLimitMB,
            0,
            1_048_576,
            "LogFile:FileSizeLimitMB must be between 0 and 1048576.");
        DataAnnotationFailures.Range(
            failures,
            nameof(LogFileOptions),
            nameof(LogFileOptions.DirectorySizeLimitMB),
            options.DirectorySizeLimitMB,
            0,
            1_048_576,
            "LogFile:DirectorySizeLimitMB must be between 0 and 1048576.");
        DataAnnotationFailures.Range(
            failures,
            nameof(LogFileOptions),
            nameof(LogFileOptions.QueueCapacity),
            options.QueueCapacity,
            1,
            1_000_000,
            "LogFile:QueueCapacity must be between 1 and 1000000.");

        if (!options.Scope.Equals("All", StringComparison.OrdinalIgnoreCase)
            && !options.Scope.Equals("Run", StringComparison.OrdinalIgnoreCase))
        {
            failures.Add("LogFile:Scope must be All or Run.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
