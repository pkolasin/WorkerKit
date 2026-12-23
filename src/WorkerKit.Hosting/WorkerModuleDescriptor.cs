namespace WorkerKit.Hosting;

/// <summary>Describes one module registered with the host, as listed by the <c>modules</c> command.</summary>
/// <param name="Name">Module name. Must not be empty or white space. Names are compared ignoring case.</param>
/// <param name="Description">Short description of the module, or <see langword="null"/>.</param>
/// <param name="Version">Module version, or <see langword="null"/> when the module does not report one.</param>
/// <param name="CommandGroups">Root command groups the module adds, or <see langword="null"/>.</param>
/// <param name="HealthCheckPrefixes">Health check name prefixes the module uses, or <see langword="null"/>.</param>
public sealed record WorkerModuleDescriptor(
    string Name,
    string? Description = null,
    string? Version = null,
    IReadOnlyList<string>? CommandGroups = null,
    IReadOnlyList<string>? HealthCheckPrefixes = null)
{
    private readonly string _name = ValidateName(Name);

    /// <summary>Module name. Must not be empty or white space. Names are compared ignoring case.</summary>
    /// <exception cref="ArgumentException"><paramref name="value"/> is empty or white space.</exception>
    public string Name
    {
        get => _name;
        init => _name = ValidateName(value);
    }

    private static string ValidateName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return name;
    }
}
