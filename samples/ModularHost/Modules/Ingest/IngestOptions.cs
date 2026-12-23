using System.ComponentModel.DataAnnotations;

namespace WorkerKit.Samples.ModularHost.Modules.Ingest;

/// <summary>Configuration for the ingest module.</summary>
public sealed class IngestOptions
{
    public const string SectionName = "Ingest";

    public bool Enabled { get; set; } = true;

    [Range(1, 3600, ErrorMessage = "Ingest:PollIntervalSeconds must be between 1 and 3600.")]
    public int PollIntervalSeconds { get; set; } = 30;

    [Required(ErrorMessage = "Ingest:SourceName is required.")]
    public string SourceName { get; set; } = "default-feed";

    [Range(1, 10000, ErrorMessage = "Ingest:BatchSize must be between 1 and 10000.")]
    public int BatchSize { get; set; } = 100;
}
