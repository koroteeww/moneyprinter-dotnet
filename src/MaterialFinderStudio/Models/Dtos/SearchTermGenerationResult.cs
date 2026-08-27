using MaterialFinderStudio.Models.Entities;

namespace MaterialFinderStudio.Models.Dtos;

public sealed class SearchTermGenerationResult
{
    public required IReadOnlyList<SearchQuery> Queries { get; init; }

    public required string PromptText { get; init; }

    public required string ResponseText { get; init; }

    public required string ArtifactPath { get; init; }
}
