namespace WorkerKit.Hosting.Workers;

/// <summary>
/// AOT-safe factory that creates and validates configured <see cref="ContinuousWorker"/> instances for a named worker type.
/// </summary>
public interface IWorkerInstanceFactory
{
    /// <summary>Type name matched against the <c>Type</c> key in configuration.</summary>
    string TypeName { get; }

    /// <summary>Creates a <see cref="ContinuousWorker"/> instance for the given <paramref name="context"/>.</summary>
    /// <param name="context">Instance name, configuration section, services, and logger factory.</param>
    /// <returns>The created worker instance.</returns>
    ContinuousWorker Create(ConfiguredWorkerContext context);

    /// <summary>Validates type-specific configuration keys for an instance section.</summary>
    /// <param name="configuration">Configuration section for one worker instance.</param>
    /// <returns>A list of validation error messages, or an empty list when valid.</returns>
    IReadOnlyList<string> Validate(IConfigurationSection configuration);
}
