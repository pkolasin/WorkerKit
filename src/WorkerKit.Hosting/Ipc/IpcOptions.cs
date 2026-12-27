namespace WorkerKit.Hosting.Ipc;

/// <summary>
/// Configuration options for the local IPC control and live-status channel (<c>Ipc</c>).
/// </summary>
public sealed class IpcOptions
{
    /// <summary>Default configuration section name. The value is <c>Ipc</c>.</summary>
    public const string SectionName = "Ipc";

    /// <summary>When <see langword="true"/>, the host starts the local IPC server (Named Pipe on Windows, Unix domain socket on Linux/macOS). Default is <see langword="true"/>.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Maximum time an IPC client waits to connect to the local server before falling back or returning Unavailable. Default is 500 milliseconds.</summary>
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Maximum time an IPC client waits for a response after connecting. Default is 5 seconds.</summary>
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// When <see langword="true"/> (and <c>Mcp:AllowedRisk</c> is <c>Destructive</c>), exposes destructive worker control tools
    /// (<c>workers_restart</c>, <c>workers_pause</c>, <c>workers_resume</c>, <c>workers_stop</c>, <c>workers_start</c>) to MCP agents.
    /// Default is <see langword="false"/>.
    /// </summary>
    public bool ExposeControlToAgents { get; set; }
}
