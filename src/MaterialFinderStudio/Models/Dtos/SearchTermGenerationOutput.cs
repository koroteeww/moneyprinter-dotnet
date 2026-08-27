namespace MaterialFinderStudio.Models.Dtos;

public sealed class SearchTermGenerationOutput
{
    public List<SearchTermGenerationItem> Queries { get; set; } = new();
}

public sealed class SearchTermGenerationItem
{
    public string Text { get; set; } = string.Empty;

    public string? QueryType { get; set; }
}
