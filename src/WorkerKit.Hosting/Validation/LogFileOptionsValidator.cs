using WorkerKit.Abstractions.Options;

namespace WorkerKit.Hosting.Validation;

/// <summary>Checks <see cref="LogFileOptions.Scope"/>.</summary>
public sealed class LogFileOptionsValidator : IValidateOptions<LogFileOptions>
{
    /// <summary>
    /// Succeeds when <see cref="LogFileOptions.Scope"/> is <c>All</c> or <c>Run</c>. The comparison ignores case.
    /// </summary>
    /// <param name="name">Named-options name. This validator does not use it.</param>
    /// <param name="options">Options to check.</param>
    /// <returns>Success, or a failure that names <c>LogFile:Scope</c>.</returns>
    public ValidateOptionsResult Validate(string? name, LogFileOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Scope.Equals("All", StringComparison.OrdinalIgnoreCase)
            || options.Scope.Equals("Run", StringComparison.OrdinalIgnoreCase))
        {
            return ValidateOptionsResult.Success;
        }

        return ValidateOptionsResult.Fail("LogFile:Scope must be All or Run.");
    }
}
