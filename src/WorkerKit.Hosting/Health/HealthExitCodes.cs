namespace WorkerKit.Hosting.Health;

/// <summary>Process exit codes for the <c>health</c> command.</summary>
/// <remarks>
/// Healthy and Degraded both use <see cref="Ok"/>, matching the combined HTTP health report,
/// which returns 200 for Degraded. A container probe therefore does not restart a live process
/// that is only degraded.
/// </remarks>
public static class HealthExitCodes
{
    /// <summary>The report is Healthy or Degraded. The value is 0.</summary>
    public const int Ok = 0;

    /// <summary>The report is Unhealthy, or the status is not a known health status. The value is 1.</summary>
    public const int Unhealthy = 1;

    /// <summary><c>health.json</c> is missing. The value is 2.</summary>
    public const int Missing = 2;

    /// <summary><c>health.json</c> is older than the staleness threshold. The value is 3.</summary>
    public const int Stale = 3;

    /// <summary><c>health.json</c> cannot be read or is not a health report. The value is 4.</summary>
    public const int Unreadable = 4;
}
