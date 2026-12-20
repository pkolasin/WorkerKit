namespace WorkerKit.Hosting.Cli;

/// <summary>
/// Selects the console log stream for the current async flow.
/// <c>run</c> leaves this unset and logs to standard output. Every other command sets it so logs use standard error.
/// </summary>
public static class ConsoleLogRouting
{
    private static readonly AsyncLocal<bool> StandardError = new();

    /// <summary>
    /// True when the current command sends console logs to standard error.
    /// <c>run</c> leaves this false. CLI commands and <c>mcp serve</c> set it for the duration of the command.
    /// </summary>
    /// <remarks>
    /// A replacement file writer can read this value for <c>LogFile:Scope</c> <c>Run</c>, which writes only from <c>run</c>.
    /// </remarks>
    public static bool UseStandardError => StandardError.Value;

    internal static IDisposable ToStandardError()
    {
        var prior = StandardError.Value;
        StandardError.Value = true;
        return new Restore(prior);
    }

    private sealed class Restore : IDisposable
    {
        private readonly bool _prior;
        private bool _disposed;

        public Restore(bool prior)
        {
            _prior = prior;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            StandardError.Value = _prior;
        }
    }
}
