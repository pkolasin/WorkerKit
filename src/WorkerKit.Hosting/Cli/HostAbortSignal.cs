using Microsoft.Extensions.Hosting;

namespace WorkerKit.Hosting.Cli;

/// <summary>
/// Remembers that <see cref="HostAbortedException"/> escaped the <c>run</c> action on the current async flow.
/// System.CommandLine's default exception handler catches exceptions thrown by command actions and turns them into exit code 1,
/// so <see cref="WorkerCommands.RunAsync(IHost, string[], CancellationToken)"/> uses this signal to rethrow the abort afterwards.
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

    public static void End() => Current.Value = null;

    internal sealed class StrongBox
    {
        public bool Aborted;
    }
}
