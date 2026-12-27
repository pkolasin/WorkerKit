namespace WorkerKit.Mcp;

/// <summary>
/// Opt-in MCP resources. A resource is listed only after the matching method is called.
/// Configuration cannot turn a resource on.
/// </summary>
public sealed class McpResourceList
{
    /// <summary>URI of the health report. The value is <c>workerkit://health</c>.</summary>
    public const string HealthUri = "workerkit://health";

    /// <summary>URI of the redacted configuration. The value is <c>workerkit://config</c>.</summary>
    public const string ConfigUri = "workerkit://config";

    /// <summary>URI of the command catalog. The value is <c>workerkit://commands</c>.</summary>
    public const string CommandsUri = "workerkit://commands";

    /// <summary>URI of the log tail. The value is <c>workerkit://logs/tail</c>.</summary>
    public const string LogTailUri = "workerkit://logs/tail";

    /// <summary>URI of the worker status document. The value is <c>workerkit://workers</c>.</summary>
    public const string WorkersUri = "workerkit://workers";

    private readonly List<string> _uris = [];

    /// <summary>Lists <see cref="HealthUri"/>.</summary>
    /// <returns>This list.</returns>
    public McpResourceList AddHealth() => Add(HealthUri);

    /// <summary>Lists <see cref="ConfigUri"/>.</summary>
    /// <returns>This list.</returns>
    public McpResourceList AddConfig() => Add(ConfigUri);

    /// <summary>Lists <see cref="CommandsUri"/>.</summary>
    /// <returns>This list.</returns>
    public McpResourceList AddCommandCatalog() => Add(CommandsUri);

    /// <summary>Lists <see cref="LogTailUri"/> when file logging is enabled.</summary>
    /// <returns>This list.</returns>
    public McpResourceList AddLogTail() => Add(LogTailUri);

    /// <summary>Lists <see cref="WorkersUri"/>.</summary>
    /// <returns>This list.</returns>
    public McpResourceList AddWorkers() => Add(WorkersUri);

    /// <summary>True when <paramref name="uri"/> was added.</summary>
    /// <param name="uri">Resource URI.</param>
    /// <returns>True when the URI is in this list.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> is null.</exception>
    public bool Contains(string uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        return _uris.Contains(uri);
    }

    internal IReadOnlyList<string> Uris => _uris;

    internal void CopyFrom(McpResourceList source)
    {
        ArgumentNullException.ThrowIfNull(source);
        foreach (var uri in source._uris)
        {
            Add(uri);
        }
    }

    private McpResourceList Add(string uri)
    {
        if (!_uris.Contains(uri))
        {
            _uris.Add(uri);
        }

        return this;
    }
}
