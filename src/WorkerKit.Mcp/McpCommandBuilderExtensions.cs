using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace WorkerKit.Mcp;

/// <summary>Registers the <c>mcp serve</c> command on a <see cref="WorkerCommands"/> catalog.</summary>
public static class McpCommandBuilderExtensions
{
    /// <summary>
    /// Adds the <c>mcp</c> group and the <c>serve</c> command.
    /// <c>mcp serve</c> runs one stdio MCP server. Each tool call uses its own scope.
    /// Protocol messages are the only bytes written to standard output. Logs stay on standard error.
    /// The command records traces and metrics on every run. Export still happens only when
    /// <c>OTEL_EXPORTER_OTLP_ENDPOINT</c> is set. <c>--json</c> is ignored.
    /// </summary>
    /// <param name="commands">Catalog that receives the group.</param>
    /// <param name="configure">
    /// Sets the initial <see cref="McpCommandOptions"/>. <see langword="null"/> leaves <see cref="CommandRisk.ReadOnly"/>.
    /// <c>Mcp:AllowedRisk</c> overrides <see cref="McpCommandOptions.AllowedRisk"/> when that key is present.
    /// </param>
    /// <returns><paramref name="commands"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="commands"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <see cref="McpCommandOptions.AllowedRisk"/> is not a defined <see cref="CommandRisk"/> value.
    /// </exception>
    /// <remarks>
    /// Resources are listed only when <paramref name="configure"/> adds them on <see cref="McpCommandOptions.Resources"/>.
    /// Streamable HTTP is not registered. <see cref="McpToolCatalog"/> is the list a later transport can host.
    /// </remarks>
    public static WorkerCommands AddMcp(this WorkerCommands commands, Action<McpCommandOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(commands);
        var configured = new McpCommandOptions();
        configure?.Invoke(configured);
        if (!Enum.IsDefined(configured.AllowedRisk))
        {
            throw new ArgumentOutOfRangeException(
                nameof(configure),
                configured.AllowedRisk,
                "AllowedRisk must be a defined CommandRisk value.");
        }

        var ceiling = configured.AllowedRisk;
        var logTailLines = configured.LogTailLines;
        var exposeControl = configured.ExposeWorkerControlTools;
        var resources = configured.Resources;
        commands.ConfigureHost(builder =>
        {
            var section = builder.Configuration.GetSection(McpCommandOptions.SectionName);
            var ipcSection = builder.Configuration.GetSection("Ipc");
            builder.Services.AddOptions<McpCommandOptions>()
                .Configure(options =>
                {
                    options.AllowedRisk = ceiling;
                    options.LogTailLines = logTailLines;
                    options.ExposeWorkerControlTools = exposeControl;
                    options.Resources.CopyFrom(resources);
                    Bind(options, section);
                    if (ipcSection["ExposeControlToAgents"] is { } exposeText && bool.TryParse(exposeText, out var parsedExpose))
                    {
                        options.ExposeWorkerControlTools = parsedExpose;
                    }
                })
                .Validate(
                    options => Enum.IsDefined(options.AllowedRisk),
                    "Mcp:AllowedRisk must be ReadOnly, Mutating, or Destructive.");
            builder.Services.AddSingleton<IOptionsChangeTokenSource<McpCommandOptions>>(
                new ConfigurationChangeTokenSource<McpCommandOptions>(section));
        });
        return commands.AddGroup(
            "mcp",
            "Model Context Protocol server for agent-visible commands.",
            group => group.Add<McpServeCommand>());
    }

    private static void Bind(McpCommandOptions options, IConfiguration section)
    {
        if (section[nameof(McpCommandOptions.AllowedRisk)] is { } riskText)
        {
            if (!Enum.TryParse(riskText, ignoreCase: true, out CommandRisk risk))
            {
                throw new InvalidOperationException(
                    "Failed to bind configuration value 'AllowedRisk' to 'WorkerKit.Abstractions.Commands.CommandRisk'.");
            }

            options.AllowedRisk = risk;
        }

        if (section[nameof(McpCommandOptions.LogTailLines)] is { } linesText)
        {
            if (!int.TryParse(linesText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var lines))
            {
                throw new InvalidOperationException(
                    "Failed to bind configuration value 'LogTailLines' to 'System.Int32'.");
            }

            options.LogTailLines = lines;
        }
    }
}
