namespace WorkerKit.Hosting.AspNetCore;

/// <summary>
/// Controls how much detail Kestrel health endpoints include in their JSON response.
/// </summary>
public enum HealthDetailMode
{
    /// <summary>
    /// Returns only <c>status</c>, <c>instance</c>, and <c>version</c>, omitting <c>entries</c>.
    /// Safe for public application ports.
    /// </summary>
    SummaryOnly = 0,

    /// <summary>
    /// Includes the <c>entries</c> object with per-check status, duration, and redacted descriptions and data.
    /// </summary>
    Detailed = 1,
}
