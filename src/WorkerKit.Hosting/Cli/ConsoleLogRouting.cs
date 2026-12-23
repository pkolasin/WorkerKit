namespace WorkerKit.Hosting.Cli;

/// <summary>
/// Selects the console log stream and initial suppression state for the current async flow.
/// <c>run</c> leaves this unset and logs to standard output. Every other command sets it so logs use standard error.
/// </summary>
public static class ConsoleLogRouting
{
    private static readonly AsyncLocal<bool> StandardError = new();
    private static readonly AsyncLocal<bool> Suppressed = new();

    /// <summary>
    /// True when the current command sends console logs to standard error.
    /// <c>run</c> leaves this false. CLI commands and <c>mcp serve</c> set it for the duration of the command.
    /// </summary>
    /// <remarks>
    /// A replacement file writer can read this value for <c>LogFile:Scope</c> <c>Run</c>, which writes only from <c>run</c>.
    /// </remarks>
    public static bool UseStandardError => StandardError.Value;

    /// <summary>
    /// True when the current command suppresses console log output from startup.
    /// Commands opt in by overriding <c>IWorkerCommand.SuppressConsoleLogging</c>.
    /// </summary>
    public static bool SuppressConsole => Suppressed.Value;

    internal static IDisposable ToStandardError()
    {
        var prior = StandardError.Value;
        StandardError.Value = true;
        return new RestoreFlag(StandardError, prior);
    }

    internal static IDisposable SuppressConsoleScope()
    {
        var prior = Suppressed.Value;
        Suppressed.Value = true;
        return new RestoreFlag(Suppressed, prior);
    }

    private sealed class RestoreFlag(AsyncLocal<bool> slot, bool prior) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            slot.Value = prior;
        }
    }
}
