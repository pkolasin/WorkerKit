using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace WorkerKit.Mcp;

/// <summary>Runs a stdio or stream MCP server for a prepared tool list.</summary>
public static class McpServerRunner
{
    /// <summary>
    /// Runs the server on <paramref name="input"/> and <paramref name="output"/> until <paramref name="cancellationToken"/> is cancelled
    /// or the input stream closes.
    /// </summary>
    /// <param name="tools">Tools from <see cref="McpToolCatalog.Create"/>.</param>
    /// <param name="input">Client-to-server bytes.</param>
    /// <param name="output">Server-to-client bytes. Nothing else may write to this stream.</param>
    /// <param name="serverName">Name sent in the server info.</param>
    /// <param name="serverVersion">Version sent in the server info.</param>
    /// <param name="loggerFactory">Logger for the transport. <see langword="null"/> disables transport logs.</param>
    /// <param name="cancellationToken">Cancels the session.</param>
    /// <param name="resources">Resources from <see cref="McpResourceCatalog.Create"/>. <see langword="null"/> or empty lists none.</param>
    /// <returns>A task that completes when the session ends.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="tools"/>, <paramref name="input"/>, <paramref name="output"/>, <paramref name="serverName"/>, or <paramref name="serverVersion"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentException"><paramref name="serverName"/> or <paramref name="serverVersion"/> is empty or white space.</exception>
    public static Task RunAsync(
        IReadOnlyList<McpServerTool> tools,
        Stream input,
        Stream output,
        string serverName,
        string serverVersion,
        ILoggerFactory? loggerFactory,
        CancellationToken cancellationToken,
        IReadOnlyList<McpServerResource>? resources = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        var transport = new StreamServerTransport(input, output, serverName, loggerFactory);
        return RunAsync(tools, resources, transport, serverName, serverVersion, loggerFactory, cancellationToken);
    }

    /// <summary>
    /// Runs the server on standard input and standard output until <paramref name="cancellationToken"/> is cancelled
    /// or standard input closes. Logs stay on the logger, which <c>mcp serve</c> routes to standard error.
    /// </summary>
    /// <param name="tools">Tools from <see cref="McpToolCatalog.Create"/>.</param>
    /// <param name="serverName">Name sent in the server info.</param>
    /// <param name="serverVersion">Version sent in the server info.</param>
    /// <param name="loggerFactory">Logger for the transport. <see langword="null"/> disables transport logs.</param>
    /// <param name="cancellationToken">Cancels the session.</param>
    /// <param name="resources">Resources from <see cref="McpResourceCatalog.Create"/>. <see langword="null"/> or empty lists none.</param>
    /// <returns>A task that completes when the session ends.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="tools"/>, <paramref name="serverName"/>, or <paramref name="serverVersion"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentException"><paramref name="serverName"/> or <paramref name="serverVersion"/> is empty or white space.</exception>
    public static Task RunStdioAsync(
        IReadOnlyList<McpServerTool> tools,
        string serverName,
        string serverVersion,
        ILoggerFactory? loggerFactory,
        CancellationToken cancellationToken,
        IReadOnlyList<McpServerResource>? resources = null)
    {
        var transport = new StdioServerTransport(serverName, loggerFactory);
        return RunAsync(tools, resources, transport, serverName, serverVersion, loggerFactory, cancellationToken);
    }

    private static async Task RunAsync(
        IReadOnlyList<McpServerTool> tools,
        IReadOnlyList<McpServerResource>? resources,
        ITransport transport,
        string serverName,
        string serverVersion,
        ILoggerFactory? loggerFactory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tools);
        ArgumentException.ThrowIfNullOrWhiteSpace(serverName);
        ArgumentException.ThrowIfNullOrWhiteSpace(serverVersion);
        var collection = new McpServerPrimitiveCollection<McpServerTool>();
        foreach (var tool in tools)
        {
            ArgumentNullException.ThrowIfNull(tool);
            collection.Add(tool);
        }

        McpServerResourceCollection? resourceCollection = null;
        if (resources is { Count: > 0 })
        {
            resourceCollection = new McpServerResourceCollection();
            foreach (var resource in resources)
            {
                ArgumentNullException.ThrowIfNull(resource);
                resourceCollection.Add(resource);
            }
        }

        var options = new ModelContextProtocol.Server.McpServerOptions
        {
            ServerInfo = new Implementation { Name = serverName, Version = serverVersion },
            ToolCollection = collection,
            ResourceCollection = resourceCollection,
            ScopeRequests = false,
        };
        await using var server = McpServer.Create(transport, options, loggerFactory);
        await server.RunAsync(cancellationToken).ConfigureAwait(false);
    }
}
