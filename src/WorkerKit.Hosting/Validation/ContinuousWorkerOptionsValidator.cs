using WorkerKit.Hosting.Workers;

namespace WorkerKit.Hosting.Validation;

internal sealed class ContinuousWorkerOptionsValidator : IValidateOptions<ContinuousWorkerOptions>
{
    private readonly IConfiguration _configuration;

    public ContinuousWorkerOptionsValidator(IConfiguration configuration)
    {
        _configuration = configuration;
    }

    public ValidateOptionsResult Validate(string? name, ContinuousWorkerOptions options)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return ValidateOptionsResult.Success;
        }

        var prefix = $"{ContinuousWorkerOptions.SectionName}:{name}";
        var section = _configuration.GetSection(prefix);
        var failures = new List<string>();
        if (section.Exists())
        {
            var rawEnabled = section["Enabled"];
            if (!string.IsNullOrWhiteSpace(rawEnabled) && !bool.TryParse(rawEnabled, out _))
            {
                failures.Add($"{prefix}:Enabled is not a valid boolean ('{rawEnabled}').");
            }
        }

        ContinuousWorkerOptionsBinding.ValidateRestartAndWatchdog(
            prefix,
            options.Restart,
            options.Watchdog,
            section,
            failures);

        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }
}
