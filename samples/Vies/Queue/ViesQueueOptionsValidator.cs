using WorkerKit.Abstractions.Options;

namespace WorkerKit.Samples.Vies.Queue;

/// <summary>Rejects an unknown VIES queue storage mode and a missing SQL connection string.</summary>
public sealed class ViesQueueOptionsValidator(IConfiguration configuration) : IValidateOptions<ViesQueueOptions>
{
    public ValidateOptionsResult Validate(string? name, ViesQueueOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _ = name;
        var storage = string.IsNullOrWhiteSpace(options.Storage) ? ViesQueueOptions.InMemory : options.Storage.Trim();
        if (storage.Equals(ViesQueueOptions.InMemory, StringComparison.OrdinalIgnoreCase)
            || storage.Equals(ViesQueueOptions.Sqlite, StringComparison.OrdinalIgnoreCase))
        {
            return ValidateOptionsResult.Success;
        }

        if (storage.Equals(ViesQueueOptions.PostgreSql, StringComparison.OrdinalIgnoreCase)
            || storage.Equals(ViesQueueOptions.SqlServer, StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(ResolveConnectionString(options, configuration)))
            {
                return ValidateOptionsResult.Fail(
                    "Queue:vies-queue:ConnectionString is required when Queue:vies-queue:Storage is "
                    + storage
                    + ". Data:ConnectionString is used when the queue connection string is empty.");
            }

            return ValidateOptionsResult.Success;
        }

        return ValidateOptionsResult.Fail(
            "Queue:vies-queue:Storage must be InMemory, Sqlite, PostgreSql, or SqlServer.");
    }

    internal static string ResolveConnectionString(ViesQueueOptions options, IConfiguration configuration)
    {
        if (!string.IsNullOrWhiteSpace(options.ConnectionString))
        {
            return options.ConnectionString.Trim();
        }

        return configuration["Data:ConnectionString"]?.Trim() ?? "";
    }
}
