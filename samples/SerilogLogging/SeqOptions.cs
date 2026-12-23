namespace WorkerKit.Samples.SerilogLogging;

/// <summary>Optional Seq sink configuration. Leave <see cref="ServerUrl"/> empty to keep Seq disabled.</summary>
public sealed class SeqOptions
{
    public const string SectionName = "Seq";

    public string ServerUrl { get; set; } = string.Empty;

    public string ApiKey { get; set; } = string.Empty;
}
