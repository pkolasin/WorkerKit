namespace WorkerKit.Hosting.Health;

/// <summary>JSON document written to <c>health.json</c>.</summary>
public sealed class HealthReportFileDocument
{
    /// <summary>Overall status: <c>Healthy</c>, <c>Degraded</c>, or <c>Unhealthy</c>.</summary>
    public string Status { get; set; } = "";

    /// <summary>UTC instant of the publish, in round-trip form ending in <c>Z</c>.</summary>
    public string Timestamp { get; set; } = "";

    /// <summary>Publisher period, in seconds, that was in effect for this publish.</summary>
    public int PublisherPeriodSeconds { get; set; }

    /// <summary>Instance name.</summary>
    public string Instance { get; set; } = "";

    /// <summary>Application version.</summary>
    public string Version { get; set; } = "";

    /// <summary>Checks, ordered by <see cref="HealthReportFileEntry.Name"/>.</summary>
    public List<HealthReportFileEntry> Entries { get; set; } = [];
}

/// <summary>One check inside <see cref="HealthReportFileDocument"/>.</summary>
public sealed class HealthReportFileEntry
{
    /// <summary>Check name.</summary>
    public string Name { get; set; } = "";

    /// <summary>Check status: <c>Healthy</c>, <c>Degraded</c>, or <c>Unhealthy</c>.</summary>
    public string Status { get; set; } = "";

    /// <summary>Check description, with secret values removed. Exception text is not stored.</summary>
    public string Description { get; set; } = "";

    /// <summary>Check duration in the invariant constant format.</summary>
    public string Duration { get; set; } = "";
}
