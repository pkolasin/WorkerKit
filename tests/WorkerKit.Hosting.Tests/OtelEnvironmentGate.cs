namespace WorkerKit.Hosting.Tests;

/// <summary>
/// Serializes tests that mutate process-wide <c>OTEL_*</c> environment variables.
/// </summary>
internal static class OtelEnvironmentGate
{
    internal static readonly SemaphoreSlim Lock = new(1, 1);
}
