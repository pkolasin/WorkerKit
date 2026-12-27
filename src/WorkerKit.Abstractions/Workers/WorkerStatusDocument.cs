namespace WorkerKit.Abstractions.Workers;

/// <summary>
/// Serializable status document published for out-of-process consumers such as the <c>workers</c> CLI command and MCP resources.
/// </summary>
public sealed class WorkerStatusDocument
{
    /// <summary>Aggregated status: <c>Healthy</c>, <c>Degraded</c>, or <c>Unhealthy</c>.</summary>
    public string Status { get; set; } = "";

    /// <summary>UTC instant of the snapshot, in round-trip format ending in <c>Z</c>.</summary>
    public string Timestamp { get; set; } = "";

    /// <summary>Publisher period, in seconds, that was in effect when this document was produced.</summary>
    public int PublisherPeriodSeconds { get; set; }

    /// <summary>Instance name.</summary>
    public string Instance { get; set; } = "";

    /// <summary>Application version.</summary>
    public string Version { get; set; } = "";

    /// <summary>Workers, ordered by <see cref="WorkerStatusEntry.Name"/>.</summary>
    public List<WorkerStatusEntry> Workers { get; set; } = [];
}

/// <summary>One worker entry inside <see cref="WorkerStatusDocument"/>.</summary>
public sealed class WorkerStatusEntry
{
    /// <summary>Unique worker name.</summary>
    public string Name { get; set; } = "";

    /// <summary>Execution model name (<c>Periodic</c>, <c>Scheduled</c>, <c>Queue</c>, or <c>Continuous</c>).</summary>
    public string Kind { get; set; } = "";

    /// <summary>Configured worker type name, or <see langword="null"/> for static workers.</summary>
    public string? Type { get; set; }

    /// <summary>Lifecycle state name (for example <c>Running</c>, <c>Degraded</c>, or <c>Faulted</c>).</summary>
    public string State { get; set; } = "";

    /// <summary>UTC instant when the worker entered <see cref="State"/>, in round-trip format.</summary>
    public string Since { get; set; } = "";

    /// <summary>UTC instant of the last recorded activity, or <see langword="null"/>.</summary>
    public string? LastActivity { get; set; }

    /// <summary>UTC instant of the last recorded success, or <see langword="null"/>.</summary>
    public string? LastSuccess { get; set; }

    /// <summary>Redacted text of the last recorded error, or <see langword="null"/>.</summary>
    public string? LastError { get; set; }

    /// <summary>Number of supervised restarts.</summary>
    public int RestartCount { get; set; }

    /// <summary>Number of consecutive failures.</summary>
    public int ConsecutiveFailures { get; set; }

    /// <summary>Redacted key-value diagnostic details.</summary>
    public Dictionary<string, string> Details { get; set; } = new(StringComparer.Ordinal);
}
