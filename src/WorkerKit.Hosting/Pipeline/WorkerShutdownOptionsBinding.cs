namespace WorkerKit.Hosting.Pipeline;

internal static class WorkerShutdownOptionsBinding
{
    public static void Bind(WorkerShutdownOptions target, IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(section);

        if (section[nameof(WorkerShutdownOptions.InputStopTimeout)] is { } inputStop
            && !string.IsNullOrWhiteSpace(inputStop)
            && TimeSpan.TryParse(inputStop, System.Globalization.CultureInfo.InvariantCulture, out var parsedInput))
        {
            target.InputStopTimeout = parsedInput;
        }

        if (section[nameof(WorkerShutdownOptions.ShutdownDrainTimeout)] is { } drainTimeout
            && !string.IsNullOrWhiteSpace(drainTimeout)
            && TimeSpan.TryParse(drainTimeout, System.Globalization.CultureInfo.InvariantCulture, out var parsedDrain))
        {
            target.ShutdownDrainTimeout = parsedDrain;
        }
    }
}

internal sealed class WorkerShutdownOptionsValidator : IValidateOptions<WorkerShutdownOptions>
{
    public ValidateOptionsResult Validate(string? name, WorkerShutdownOptions options)
    {
        var failures = new List<string>();
        if (options.InputStopTimeout <= TimeSpan.Zero)
        {
            failures.Add("Workers:Shutdown:InputStopTimeout must be greater than zero.");
        }

        if (options.ShutdownDrainTimeout < TimeSpan.Zero)
        {
            failures.Add("Workers:Shutdown:ShutdownDrainTimeout must not be negative.");
        }

        return failures.Count > 0 ? ValidateOptionsResult.Fail(failures) : ValidateOptionsResult.Success;
    }
}
