using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace WorkerKit.Hosting.Validation;

/// <summary>
/// Rejects health check registrations whose names differ only by case or repeat exactly.
/// <see cref="HealthReport.Entries"/> keys are case-insensitive, so such duplicates otherwise fail
/// only when the first health report is built.
/// </summary>
internal sealed class DuplicateHealthCheckNameValidator : IValidateOptions<HealthCheckServiceOptions>
{
    public ValidateOptionsResult Validate(string? name, HealthCheckServiceOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        List<string>? duplicates = null;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var registration in options.Registrations)
        {
            if (!seen.Add(registration.Name))
            {
                duplicates ??= [];
                if (!duplicates.Contains(registration.Name, StringComparer.OrdinalIgnoreCase))
                {
                    duplicates.Add(registration.Name);
                }
            }
        }

        if (duplicates is null)
        {
            return ValidateOptionsResult.Success;
        }

        duplicates.Sort(StringComparer.OrdinalIgnoreCase);
        return ValidateOptionsResult.Fail(
            "Duplicate health check names were registered: " + string.Join(", ", duplicates.Select(static item => "'" + item + "'"))
            + ". Health check names must be unique, ignoring case. Prefix module checks, for example 'idp:db' and 'core:db'.");
    }
}
