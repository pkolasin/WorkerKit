using Microsoft.Extensions.Hosting;

namespace WorkerKit.Hosting.Cli;

/// <summary>
/// Remembers that <see cref="HostAbortedException"/> escaped the <c>run</c> action on the current async flow.
/// System.CommandLine's default exception handler catches exceptions thrown by command actions and turns them into exit code 1,
/// so <see cref="WorkerCommands.RunAsync(IHost, string[], CancellationToken)"/> uses this signal to rethrow the abort afterwards.
/// Startup failures on ASP.NET Core TestServer are propagated the same way.
/// </summary>
internal static class HostAbortSignal
{
    private static readonly AsyncLocal<StrongBox?> Current = new();

    public static void Begin() => Current.Value = new StrongBox();

    public static void MarkAborted()
    {
        if (Current.Value is { } box)
        {
            box.Aborted = true;
        }
    }

    public static bool IsAborted => Current.Value?.Aborted ?? false;

    /// <summary>Records a startup failure that must escape the entry point when the host runs on ASP.NET Core TestServer.</summary>
    public static void MarkFailed(Exception exception)
    {
        if (Current.Value is { } box)
        {
            box.Failure ??= exception;
        }
    }

    public static Exception? Failure => Current.Value?.Failure;

    public static void End() => Current.Value = null;

    internal sealed class StrongBox
    {
        public bool Aborted;
        public Exception? Failure;
    }
}
