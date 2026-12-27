using WorkerKit.Abstractions.Workers;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using WorkerKit.Abstractions.Instances;
using WorkerKit.Abstractions.Options;
using WorkerKit.Abstractions.Security;
using WorkerKit.Hosting.Configuration;
using WorkerKit.Hosting.Health;
using WorkerKit.Hosting.Logging;

namespace WorkerKit.Mcp;

/// <summary>Builds the opt-in MCP resources and the snapshot list.</summary>
public static class McpResourceCatalog
{
    private const string JsonMime = "application/json";
    private const string TextMime = "text/plain";

    private static readonly ResourceDefinition[] Definitions =
    [
        new(
            McpResourceList.HealthUri,
            "health",
            "The latest health.json report. A missing, stale, or unreadable file has status Unknown.",
            JsonMime),
        new(
            McpResourceList.ConfigUri,
            "config",
            "Effective configuration. Secret values are masked. Sections come from the options catalog when it has entries.",
            JsonMime),
        new(
            McpResourceList.CommandsUri,
            "commands",
            "Agent-visible commands with their risk annotations and input schemas.",
            JsonMime),
        new(
            McpResourceList.LogTailUri,
            "logs",
            "The last lines of the newest log file. Omitted when LogFile:Enabled is false. The line limit defaults to 200 and is capped at 1000.",
            TextMime),
        new(
            McpResourceList.WorkersUri,
            "workers",
            "Current worker status from workers.json.",
            JsonMime),
    ];

    /// <summary>
    /// Builds the resources selected on <paramref name="options"/>.
    /// <see cref="McpResourceList.LogTailUri"/> is omitted when <see cref="ILogFileLocation.IsEnabled"/> is false.
    /// </summary>
    /// <param name="options">Risk ceiling and resource selection. <see langword="null"/> selects nothing.</param>
    /// <param name="catalog">Command catalog used by <see cref="McpResourceList.CommandsUri"/>.</param>
    /// <param name="scopes">Factory used for one scope per read.</param>
    /// <returns>The resources, ordered by URI.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="catalog"/> or <paramref name="scopes"/> is null.</exception>
    public static IReadOnlyList<McpServerResource> Create(
        McpCommandOptions? options,
        WorkerCommandCatalog catalog,
        IServiceScopeFactory scopes)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(scopes);
        var selected = options?.Resources;
        if (selected is null)
        {
            return [];
        }

        var fileLogging = FileLoggingEnabled(scopes);
        var resources = new List<McpServerResource>();
        foreach (var definition in Selected(selected))
        {
            if (definition.Uri == McpResourceList.LogTailUri && !fileLogging)
            {
                continue;
            }

            resources.Add(new CallbackMcpResource(
                definition.Uri,
                definition.Name,
                definition.Description,
                definition.MimeType,
                cancellationToken => ReadAsync(definition.Uri, options!, catalog, scopes, cancellationToken)));
        }

        return resources;
    }

    /// <summary>
    /// Writes the selected resources as indented JSON.
    /// The document has a <c>resources</c> array of <c>uri</c>, <c>name</c>, <c>description</c>, and <c>mimeType</c>.
    /// The log resource is included when it was registered, including when file logging is later disabled.
    /// </summary>
    /// <param name="options">Resource selection. <see langword="null"/> writes an empty array.</param>
    /// <returns>The JSON document, ending in a newline, with LF line endings.</returns>
    public static string Describe(McpCommandOptions? options)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            WriteResources(writer, options);
            writer.WriteEndObject();
        }

        stream.WriteByte((byte)'\n');
        return System.Text.Encoding.UTF8.GetString(stream.ToArray()).ReplaceLineEndings("\n");
    }

    internal static void WriteResources(Utf8JsonWriter writer, McpCommandOptions? options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WritePropertyName("resources");
        writer.WriteStartArray();
        if (options is not null)
        {
            foreach (var definition in Selected(options.Resources))
            {
                writer.WriteStartObject();
                writer.WriteString("uri", definition.Uri);
                writer.WriteString("name", definition.Name);
                writer.WriteString("description", definition.Description);
                writer.WriteString("mimeType", definition.MimeType);
                writer.WriteEndObject();
            }
        }

        writer.WriteEndArray();
    }

    private static IEnumerable<ResourceDefinition> Selected(McpResourceList resources)
    {
        foreach (var definition in Definitions.OrderBy(static item => item.Uri, StringComparer.Ordinal))
        {
            if (resources.Contains(definition.Uri))
            {
                yield return definition;
            }
        }
    }

    private static bool FileLoggingEnabled(IServiceScopeFactory scopes)
    {
        using var scope = scopes.CreateScope();
        return scope.ServiceProvider.GetService<ILogFileLocation>() is { IsEnabled: true };
    }

    private static async Task<string> ReadAsync(
        string uri,
        McpCommandOptions options,
        WorkerCommandCatalog catalog,
        IServiceScopeFactory scopes,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var scope = scopes.CreateScope();
        var services = scope.ServiceProvider;
        var redactor = services.GetRequiredService<IRedactor>();
        if (uri == McpResourceList.HealthUri)
        {
            var instance = services.GetRequiredService<IInstanceContext>();
            var health = services.GetRequiredService<IOptions<HealthOptions>>().Value;
            var time = services.GetRequiredService<TimeProvider>();
            return ReadHealth(HealthReportFile.GetPath(instance), health, time.GetUtcNow(), redactor);
        }

        if (uri == McpResourceList.ConfigUri)
        {
            return McpConfigurationDocument.Write(
                services.GetRequiredService<IConfiguration>(),
                services.GetRequiredService<OptionsSectionCatalog>(),
                redactor);
        }

        if (uri == McpResourceList.CommandsUri)
        {
            return McpToolCatalog.DescribeTools(catalog, options);
        }

        if (uri == McpResourceList.WorkersUri)
        {
            var reader = services.GetService<IWorkerStatusReader>()
                ?? new FileWorkerStatusReader(
                    services.GetRequiredService<IInstanceContext>(),
                    services.GetRequiredService<IOptionsMonitor<HealthOptions>>(),
                    services.GetRequiredService<TimeProvider>());
            return await ReadWorkersAsync(reader, redactor, cancellationToken).ConfigureAwait(false);
        }

        if (uri == McpResourceList.LogTailUri)
        {
            if (services.GetService<ILogFileLocation>() is not { IsEnabled: true } location)
            {
                return "File logging is not configured.\n";
            }

            return McpLogTail.Read(location.Directory, location.FilePattern, options.LogTailLines, redactor);
        }

        return "The resource is not registered.\n";
    }

    internal static async Task<string> ReadWorkersAsync(
        IWorkerStatusReader reader,
        IRedactor redactor,
        CancellationToken cancellationToken = default)
    {
        var evaluation = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (evaluation.Kind != WorkerStatusReadKind.Fresh || evaluation.Document is null)
        {
            var reason = evaluation.Kind switch
            {
                WorkerStatusReadKind.Missing => "missing",
                WorkerStatusReadKind.Stale => "stale",
                _ => "unreadable",
            };
            using var errStream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(errStream, new JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();
                writer.WriteBoolean("available", false);
                writer.WriteString("reason", reason);
                writer.WriteString("message", redactor.Redact(evaluation.Message));
                writer.WriteEndObject();
            }

            errStream.WriteByte((byte)'\n');
            return System.Text.Encoding.UTF8.GetString(errStream.ToArray()).ReplaceLineEndings("\n");
        }

        var json = WorkerStatusFile.Serialize(evaluation.Document, includeWorkers: true);
        return json + "\n";
    }

    internal static string ReadHealth(string path, HealthOptions health, DateTimeOffset utcNow, IRedactor redactor)
    {
        var evaluation = HealthReportFile.Evaluate(path, health, utcNow);
        if (evaluation.Kind != HealthReportFileKind.Fresh || evaluation.Document is null)
        {
            var reason = evaluation.Kind switch
            {
                HealthReportFileKind.Missing => "missing",
                HealthReportFileKind.Stale => "stale",
                _ => "unreadable",
            };
            var message = evaluation.Kind switch
            {
                HealthReportFileKind.Missing => "health.json is missing.",
                HealthReportFileKind.Stale => "health.json is stale.",
                _ => "health.json could not be read.",
            };
            return "{\"status\":\"Unknown\",\"reason\":"
                + JsonSerializer.Serialize(reason, McpJsonContext.Default.String)
                + ",\"message\":"
                + JsonSerializer.Serialize(message, McpJsonContext.Default.String)
                + "}";
        }

        var json = File.ReadAllText(path);
        return redactor.Redact(json);
    }

    private sealed record ResourceDefinition(string Uri, string Name, string Description, string MimeType);
}
