using MaterialFinderStudio.Models.Enums;

namespace MaterialFinderStudio.Models.Entities;

public class ProviderSearchRun
{
    public Guid Id { get; set; }

    public Guid TaskItemId { get; set; }

    public TaskItem? TaskItem { get; set; }

    public Guid SearchQueryId { get; set; }

    public SearchQuery? SearchQuery { get; set; }

    public string ProviderName { get; set; } = string.Empty;

    public ProviderSearchStatus Status { get; set; } = ProviderSearchStatus.Pending;

    public string? AssetId { get; set; }

    public string? QueryText { get; set; }

    public string? SourceUrl { get; set; }

    public string? ErrorMessage { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime? StartedAtUtc { get; set; }

    public DateTime? CompletedAtUtc { get; set; }

    public ICollection<MaterialAsset> MaterialAssets { get; set; } = new List<MaterialAsset>();
}
