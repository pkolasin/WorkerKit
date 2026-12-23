using System.ComponentModel.DataAnnotations;

namespace WorkerKit.Samples.ModularHost.Modules.Audit;

/// <summary>Configuration for the audit module.</summary>
public sealed class AuditOptions
{
    public const string SectionName = "Audit";

    public bool Enabled { get; set; } = true;

    [Range(1, 3600, ErrorMessage = "Audit:PollIntervalSeconds must be between 1 and 3600.")]
    public int PollIntervalSeconds { get; set; } = 60;

    [Range(1, 3650, ErrorMessage = "Audit:RetentionDays must be between 1 and 3650.")]
    public int RetentionDays { get; set; } = 30;
}
