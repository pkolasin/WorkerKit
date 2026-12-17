using ModelContextProtocol.Server;
using WorkerKit.Abstractions.Identity;
using WorkerKit.Hosting.Cli;

namespace WorkerKit.Mcp;

/// <summary>
/// <c>mcp serve</c>. One long-lived host serves the agent-visible catalog over stdio.
/// </summary>
public sealed class McpServeCommand(
    IOptions<McpCommandOptions> options,
    WorkerCommandCatalog catalog,
    IServiceScopeFactory scopes,
    ILogger<McpServeCommand> logger,
    ILoggerFactory loggerFactory,
    WorkerAppIdentity identity,
    IHostApplicationLifetime lifetime,
    ICommandOutput output) : IWorkerCommand
{
    /// <summary>Command name <c>serve</c>. The command is not itself an agent tool.</summary>
    public static CommandSpec Spec { get; } = new(
        "serve",
        "Serve agent-visible commands as MCP tools on standard input and output. Logs stay on standard error. --json is ignored.");

    /// <summary>Every <c>mcp serve</c> run records traces and metrics. Export still follows the OTLP endpoint.</summary>
    public static bool EnableTelemetry => true;

    /// <summary>Standard output is the MCP protocol. The host does not write a JSON envelope.</summary>
    public static bool OwnsStandardOutput => true;

    /// <summary>Builds the tool list and runs until standard input closes or the host stops.</summary>
    /// <param name="args">Unused. The command has no parameters.</param>
    /// <param name="cancellationToken">Stops the server.</param>
    /// <returns>0 when the server stops because it was cancelled. 1 when the tool list cannot be built.</returns>
    public async Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(args);
        IReadOnlyList<McpServerTool> tools;
        IReadOnlyList<McpServerResource> resources;
        try
        {
            tools = McpToolCatalog.Create(catalog, options.Value, scopes, logger);
            resources = McpResourceCatalog.Create(options.Value, catalog, scopes);
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentOutOfRangeException or OptionsValidationException)
        {
            output.WriteError(exception.Message);
            return ExitCodes.Error;
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.ApplicationStopping);
        try
        {
            await McpServerRunner.RunStdioAsync(tools, identity.Name, identity.Version, loggerFactory, stop.Token, resources)
                .ConfigureAwait(false);
            return ExitCodes.Success;
        }
        catch (OperationCanceledException)
        {
            return ExitCodes.Success;
        }
    }
}
