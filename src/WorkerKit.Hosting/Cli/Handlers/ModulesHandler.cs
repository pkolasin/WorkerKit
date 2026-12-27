namespace WorkerKit.Hosting.Cli.Handlers;

/// <summary>Prints the modules registered with the host for the <c>modules</c> command.</summary>
public sealed class ModulesHandler
{
    private readonly ICommandOutput _output;
    private readonly IWorkerModuleCatalog _catalog;

    /// <summary>Stores the services the command uses.</summary>
    /// <param name="output">Destination for the module list or the JSON envelope payload.</param>
    /// <param name="catalog">Modules registered with the host.</param>
    /// <exception cref="ArgumentNullException"><paramref name="output"/> or <paramref name="catalog"/> is <see langword="null"/>.</exception>
    public ModulesHandler(ICommandOutput output, IWorkerModuleCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(catalog);
        _output = output;
        _catalog = catalog;
    }

    /// <summary>
    /// Writes the registered modules. Text mode writes one block per module, or a message when none is registered.
    /// JSON mode writes <c>modules</c> as an array of module objects.
    /// </summary>
    /// <returns><see cref="ExitCodes.Success"/>.</returns>
    public int Execute()
    {
        var payload = new ModulesPayload();
        foreach (var module in _catalog.Modules)
        {
            payload.Modules.Add(new ModulePayload
            {
                Name = module.Name,
                Description = module.Description,
                Version = module.Version,
                CommandGroups = module.CommandGroups is null ? [] : [.. module.CommandGroups],
                HealthCheckPrefixes = module.HealthCheckPrefixes is null ? [] : [.. module.HealthCheckPrefixes],
                WorkerTypes = module.WorkerTypes is null ? [] : [.. module.WorkerTypes],
            });
        }

        _output.WriteResult(payload, CommandJsonContext.Default.ModulesPayload, Format);
        return ExitCodes.Success;
    }

    private static string Format(ModulesPayload payload)
    {
        if (payload.Modules.Count == 0)
        {
            return "No modules are registered.";
        }

        var lines = new List<string> { "Registered modules:" };
        foreach (var module in payload.Modules)
        {
            lines.Add("  " + module.Name + (string.IsNullOrWhiteSpace(module.Version) ? "" : " " + module.Version));
            if (!string.IsNullOrWhiteSpace(module.Description))
            {
                lines.Add("    Description: " + module.Description);
            }

            if (module.CommandGroups.Count > 0)
            {
                lines.Add("    Command groups: " + string.Join(", ", module.CommandGroups));
            }

            if (module.HealthCheckPrefixes.Count > 0)
            {
                lines.Add("    Health check prefixes: " + string.Join(", ", module.HealthCheckPrefixes));
            }

            if (module.WorkerTypes.Count > 0)
            {
                lines.Add("    Worker types: " + string.Join(", ", module.WorkerTypes));
            }
        }

        return string.Join(Environment.NewLine, lines);
    }
}
