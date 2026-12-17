namespace WorkerKit.Mcp;

/// <summary>
/// Ceiling for tools exposed by <c>mcp serve</c>.
/// A tool is listed only when its <see cref="CommandSpec.Risk"/> is defined and less than or equal to <see cref="AllowedRisk"/>.
/// </summary>
/// <remarks>
/// The registration callback sets the initial value. Configuration section <see cref="SectionName"/> replaces
/// <see cref="AllowedRisk"/> when <c>Mcp:AllowedRisk</c> is present. The default is <see cref="CommandRisk.ReadOnly"/>.
/// </remarks>
public sealed class McpCommandOptions
{
    /// <summary>Configuration section bound over the registration callback. The value is <c>Mcp</c>.</summary>
    public const string SectionName = "Mcp";

    /// <summary>
    /// Highest <see cref="CommandRisk"/> listed as a tool.
    /// <see cref="CommandRisk.ReadOnly"/> is the default. <see cref="CommandRisk.Mutating"/> also lists mutating tools.
    /// <see cref="CommandRisk.Destructive"/> also lists destructive tools, which still require <c>confirm: true</c>.
    /// </summary>
    public CommandRisk AllowedRisk { get; set; } = CommandRisk.ReadOnly;
}
