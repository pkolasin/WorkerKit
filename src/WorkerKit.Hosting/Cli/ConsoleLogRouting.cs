namespace WorkerKit.Hosting.Cli;

/// <summary>
/// Selects the console log stream for the current async flow.
/// <c>run</c> leaves this unset and logs to standard output. Every other command sets it so logs use standard error.
/// </summary>
internal static class ConsoleLogRouting
{
    private static readonly AsyncLocal<bool> StandardError = new();

    public static bool UseStandardError => StandardError.Value;

    public static IDisposable ToStandardError()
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
