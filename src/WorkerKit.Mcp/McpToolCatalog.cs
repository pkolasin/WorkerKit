using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace WorkerKit.Mcp;

/// <summary>
/// Builds MCP tools from a <see cref="WorkerCommandCatalog"/>.
/// Commands without <see cref="CommandSpec.ForAgents"/> are omitted. <c>run</c> and <c>help</c> are not in the catalog.
/// A tool whose risk is above <see cref="McpCommandOptions.AllowedRisk"/> is omitted.
/// <see cref="CommandParameter.IsSensitive"/> parameters are omitted from the input schema.
/// </summary>
/// <remarks>
/// This is the list a later transport, including Streamable HTTP, can host.
/// <see cref="Describe"/> also writes the resources selected on <see cref="McpCommandOptions.Resources"/>.
/// </remarks>
public static class McpToolCatalog
{
    /// <summary>
    /// Builds one <see cref="McpServerTool"/> per visible command.
    /// Each call runs in its own scope and writes through <see cref="CommandOutputScope"/>.
    /// </summary>
    /// <param name="catalog">Commands registered on the host.</param>
    /// <param name="options">Risk ceiling. <see langword="null"/> uses <see cref="CommandRisk.ReadOnly"/>.</param>
    /// <param name="scopes">Factory used for one scope per tool call.</param>
    /// <param name="logger">Receives one audit line per call. Argument values are not logged.</param>
    /// <returns>The tools, ordered by tool name.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="catalog"/>, <paramref name="scopes"/>, or <paramref name="logger"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <see cref="McpCommandOptions.AllowedRisk"/> is not a defined <see cref="CommandRisk"/> value.
    /// </exception>
    /// <exception cref="InvalidOperationException">Two commands map to the same tool name, or a parameter uses a reserved property name.</exception>
    public static IReadOnlyList<McpServerTool> Create(
        WorkerCommandCatalog catalog,
        McpCommandOptions? options,
        IServiceScopeFactory scopes,
        ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        ArgumentNullException.ThrowIfNull(logger);
        var tools = new List<McpServerTool>();
        foreach (var definition in Project(catalog, options))
        {
            tools.Add(new CatalogTool(definition, scopes, logger));
        }

        return tools;
    }

    /// <summary>
    /// Writes the visible tool list as indented JSON.
    /// The document has a <c>tools</c> array of <c>name</c>, <c>description</c>, <c>inputSchema</c>, and <c>annotations</c>,
    /// then a <c>resources</c> array for the resources selected on <paramref name="options"/>.
    /// </summary>
    /// <param name="catalog">Commands registered on the host.</param>
    /// <param name="options">Risk ceiling. <see langword="null"/> uses <see cref="CommandRisk.ReadOnly"/>.</param>
    /// <returns>The JSON document, ending in a newline, with LF line endings.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="catalog"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <see cref="McpCommandOptions.AllowedRisk"/> is not a defined <see cref="CommandRisk"/> value.
    /// </exception>
    /// <exception cref="InvalidOperationException">Two commands map to the same tool name, or a parameter uses a reserved property name.</exception>
    public static string Describe(WorkerCommandCatalog catalog, McpCommandOptions? options)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            WriteTools(writer, catalog, options);
            McpResourceCatalog.WriteResources(writer, options);
            writer.WriteEndObject();
        }

        stream.WriteByte((byte)'\n');
        return System.Text.Encoding.UTF8.GetString(stream.ToArray()).ReplaceLineEndings("\n");
    }

    /// <summary>
    /// Writes the visible tool list as indented JSON with no resource array.
    /// This is the body of <c>workerkit://commands</c>.
    /// </summary>
    /// <param name="catalog">Commands registered on the host.</param>
    /// <param name="options">Risk ceiling. <see langword="null"/> uses <see cref="CommandRisk.ReadOnly"/>.</param>
    /// <returns>The JSON document, ending in a newline, with LF line endings.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="catalog"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <see cref="McpCommandOptions.AllowedRisk"/> is not a defined <see cref="CommandRisk"/> value.
    /// </exception>
    /// <exception cref="InvalidOperationException">Two commands map to the same tool name, or a parameter uses a reserved property name.</exception>
    public static string DescribeTools(WorkerCommandCatalog catalog, McpCommandOptions? options)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            WriteTools(writer, catalog, options);
            writer.WriteEndObject();
        }

        stream.WriteByte((byte)'\n');
        return System.Text.Encoding.UTF8.GetString(stream.ToArray()).ReplaceLineEndings("\n");
    }

    private static void WriteTools(Utf8JsonWriter writer, WorkerCommandCatalog catalog, McpCommandOptions? options)
    {
        writer.WritePropertyName("tools");
        writer.WriteStartArray();
        foreach (var definition in Project(catalog, options))
        {
            var tool = definition.ProtocolTool;
            writer.WriteStartObject();
            writer.WriteString("name", tool.Name);
            writer.WriteString("description", tool.Description);
            writer.WritePropertyName("inputSchema");
            tool.InputSchema.WriteTo(writer);
            writer.WritePropertyName("annotations");
            writer.WriteStartObject();
            writer.WriteBoolean("readOnlyHint", tool.Annotations!.ReadOnlyHint!.Value);
            writer.WriteBoolean("destructiveHint", tool.Annotations.DestructiveHint!.Value);
            writer.WriteBoolean("idempotentHint", tool.Annotations.IdempotentHint!.Value);
            writer.WriteBoolean("openWorldHint", tool.Annotations.OpenWorldHint!.Value);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    internal static IReadOnlyList<ToolDefinition> Project(WorkerCommandCatalog catalog, McpCommandOptions? options)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var ceiling = options?.AllowedRisk ?? CommandRisk.ReadOnly;
        if (!Enum.IsDefined(ceiling))
        {
            throw new ArgumentOutOfRangeException(nameof(options), ceiling, "AllowedRisk must be a defined CommandRisk value.");
        }

        var definitions = new List<ToolDefinition>();
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var registration in catalog.Commands)
        {
            var spec = registration.Spec;
            if (!spec.AgentVisible || spec.Risk is not { } risk || !Enum.IsDefined(risk) || risk > ceiling)
            {
                continue;
            }

            if (IsWorkerControlCommand(registration.Path) && !(options?.ExposeWorkerControlTools ?? false))
            {
                continue;
            }

            var name = McpToolNames.FromPath(registration.Path);
            if (!names.TryAdd(name, registration.PathText))
            {
                throw new InvalidOperationException(
                    $"MCP tool name '{name}' is used by '{names[name]}' and '{registration.PathText}'.");
            }

            definitions.Add(Define(registration, name, risk));
        }

        definitions.Sort(static (left, right) => string.CompareOrdinal(left.Name, right.Name));
        return definitions;
    }

    private static ToolDefinition Define(WorkerCommandRegistration registration, string name, CommandRisk risk)
    {
        var spec = registration.Spec;
        var dryRunOption = FindDryRun(spec);
        var exposesDryRun = spec.SupportsDryRun;
        var parameters = new List<ExposedParameter>();
        var reserved = new HashSet<string>(StringComparer.Ordinal);
        foreach (var parameter in spec.Parameters)
        {
            var propertyName = ReferenceEquals(parameter, dryRunOption)
                ? "dry_run"
                : McpToolNames.PropertyName(parameter);
            if (propertyName is "confirm" or "dry_run" && !ReferenceEquals(parameter, dryRunOption))
            {
                throw new InvalidOperationException(
                    $"Command '{registration.PathText}' parameter '{parameter.Name}' uses the reserved MCP property '{propertyName}'.");
            }

            if (!reserved.Add(propertyName))
            {
                throw new InvalidOperationException(
                    $"Command '{registration.PathText}' uses MCP property '{propertyName}' more than once.");
            }

            parameters.Add(new ExposedParameter { Parameter = parameter, PropertyName = propertyName });
        }

        if (exposesDryRun && dryRunOption is null && !reserved.Add("dry_run"))
        {
            throw new InvalidOperationException(
                $"Command '{registration.PathText}' uses MCP property 'dry_run' more than once.");
        }

        var requiresConfirm = risk == CommandRisk.Destructive;
        var schema = InputSchema.Create(parameters, requiresConfirm, exposesDryRun, dryRunOption);
        var annotations = new ToolAnnotations
        {
            ReadOnlyHint = risk == CommandRisk.ReadOnly,
            DestructiveHint = risk == CommandRisk.Destructive,
            IdempotentHint = spec.Idempotent,
            OpenWorldHint = spec.OpenWorld,
        };
        return new ToolDefinition
        {
            Registration = registration,
            Name = name,
            Risk = risk,
            ProtocolTool = new Tool
            {
                Name = name,
                Description = spec.Description,
                InputSchema = schema,
                Annotations = annotations,
            },
            Parameters = parameters,
            RequiresConfirm = requiresConfirm,
            ExposesDryRun = exposesDryRun,
            DryRunOption = dryRunOption,
        };
    }

    private static CommandOption<bool>? FindDryRun(CommandSpec spec)
    {
        foreach (var parameter in spec.Parameters)
        {
            if (parameter is CommandOption<bool> option
                && !option.IsSensitive
                && McpToolNames.PropertyName(option) is "dry-run" or "dry_run")
            {
                return option;
            }
        }

        return null;
    }

    private static bool IsWorkerControlCommand(IReadOnlyList<string> path) =>
        path.Count == 2 && string.Equals(path[0], "workers", StringComparison.Ordinal);
}
