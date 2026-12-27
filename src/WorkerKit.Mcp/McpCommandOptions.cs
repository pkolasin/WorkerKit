namespace WorkerKit.Mcp;

/// <summary>
/// Ceiling for tools exposed by <c>mcp serve</c>.
/// A tool is listed only when its <see cref="CommandSpec.Risk"/> is defined and less than or equal to <see cref="AllowedRisk"/>.
/// </summary>
/// <remarks>
/// The registration callback sets the initial value. Configuration section <see cref="SectionName"/> replaces
/// <see cref="AllowedRisk"/> when <c>Mcp:AllowedRisk</c> is present, and <see cref="LogTailLines"/> when
/// <c>Mcp:LogTailLines</c> is present. The default risk is <see cref="CommandRisk.ReadOnly"/>.
/// Resource URIs are copied from the callback and are not enabled by configuration.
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

    /// <summary>
    /// Resources listed by <c>mcp serve</c>. Empty until the registration callback adds them.
    /// </summary>
    public McpResourceList Resources { get; } = new();

    /// <summary>
    /// When <see langword="true"/> (and <see cref="AllowedRisk"/> is <see cref="CommandRisk.Destructive"/>),
    /// exposes destructive worker control tools (<c>workers_restart</c>, <c>workers_pause</c>, <c>workers_resume</c>,
    /// <c>workers_stop</c>, <c>workers_start</c>). Bound from <c>Ipc:ExposeControlToAgents</c>. Default is <see langword="false"/>.
    /// </summary>
    public bool ExposeWorkerControlTools { get; set; }

    /// <summary>
    /// Number of log lines <see cref="McpResourceList.LogTailUri"/> returns.
    /// Values below 1 are read as 1. Values above <see cref="MaxLogTailLines"/> are read as that cap.
    /// <c>Mcp:LogTailLines</c> replaces the callback value when that key is present.
    /// </summary>
    /// <remarks>The initializer is <see cref="DefaultLogTailLines"/>.</remarks>
    public int LogTailLines { get; set; } = DefaultLogTailLines;

    /// <summary>Default for <see cref="LogTailLines"/>. The value is 200.</summary>
    public const int DefaultLogTailLines = 200;

    /// <summary>Hard cap for <see cref="LogTailLines"/>. The value is 1000.</summary>
    public const int MaxLogTailLines = 1000;

    /// <summary>Clamps <paramref name="lines"/> to 1 through <see cref="MaxLogTailLines"/>.</summary>
    /// <param name="lines">Requested line count.</param>
    /// <returns>The count the log tail reads.</returns>
    public static int ClampLogTailLines(int lines)
    {
        if (lines < 1)
        {
            return 1;
        }

        if (lines > MaxLogTailLines)
        {
            return MaxLogTailLines;
        }

        return lines;
    }
}
