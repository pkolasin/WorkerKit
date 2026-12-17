namespace WorkerKit.Hosting.Health;

/// <summary>How a read of <c>health.json</c> turned out.</summary>
public enum HealthReportFileKind
{
    /// <summary>The file is present, readable, and within the staleness threshold.</summary>
    Fresh = 0,

    /// <summary>The file is not in the instance directory.</summary>
    Missing = 1,

    /// <summary>The file is readable and older than the staleness threshold.</summary>
    Stale = 2,

    /// <summary>The file cannot be read, or its JSON is not a health report.</summary>
    Unreadable = 3,
}
