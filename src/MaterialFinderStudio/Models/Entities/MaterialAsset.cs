using MaterialFinderStudio.Models.Enums;

namespace MaterialFinderStudio.Models.Entities;

public class MaterialAsset
{
    public Guid Id { get; set; }

    public Guid TaskItemId { get; set; }

    public TaskItem? TaskItem { get; set; }

    public Guid? ProviderSearchRunId { get; set; }

    public ProviderSearchRun? ProviderSearchRun { get; set; }

    public string ProviderName { get; set; } = string.Empty;

    public string AssetId { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string? Description { get; set; }

    public string? SourceUrl { get; set; }

    public string? LocalPath { get; set; }

    public string? SourceName { get; set; }

    public string? AuthorName { get; set; }

    public string? LicenseType { get; set; }

    public string? AttributionText { get; set; }

    public int? Width { get; set; }

    public int? Height { get; set; }

    public string? RawJson { get; set; }

    /// <summary>
    /// Lowercase hex SHA-256 of the downloaded file bytes. Used to dedupe
    /// identical content across providers and within one provider.
    /// </summary>
    [System.ComponentModel.DataAnnotations.MaxLength(64)]
    public string? ContentHashSha256 { get; set; }

    public MaterialReviewStatus ReviewStatus { get; set; } = MaterialReviewStatus.New;

    public DateTime CreatedAtUtc { get; set; }

    public DateTime? ReviewedAtUtc { get; set; }
}
