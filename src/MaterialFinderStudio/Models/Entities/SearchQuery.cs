using MaterialFinderStudio.Models.Enums;

namespace MaterialFinderStudio.Models.Entities;

public class SearchQuery
{
    public Guid Id { get; set; }

    public Guid TaskItemId { get; set; }

    public TaskItem? TaskItem { get; set; }

    public SearchQueryType QueryType { get; set; } = SearchQueryType.Primary;

    public string Text { get; set; } = string.Empty;

    public int SortOrder { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime? UpdatedAtUtc { get; set; }

    public ICollection<ProviderSearchRun> ProviderSearchRuns { get; set; } = new List<ProviderSearchRun>();
}
