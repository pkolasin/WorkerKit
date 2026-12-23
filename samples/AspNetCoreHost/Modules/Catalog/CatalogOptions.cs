using System.ComponentModel.DataAnnotations;

namespace WorkerKit.Samples.AspNetCoreHost.Modules.Catalog;

/// <summary>Configuration for the catalog module.</summary>
public sealed class CatalogOptions
{
    public const string SectionName = "Catalog";

    [Required(ErrorMessage = "Catalog:StoreName is required.")]
    public string StoreName { get; set; } = "memory";

    [Range(0, 1_000_000, ErrorMessage = "Catalog:ItemCount must be between 0 and 1000000.")]
    public int ItemCount { get; set; } = 42;
}
