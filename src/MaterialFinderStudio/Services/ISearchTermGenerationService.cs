using MaterialFinderStudio.Models.Dtos;

namespace MaterialFinderStudio.Services;

public interface ISearchTermGenerationService
{
    Task<SearchTermGenerationResult?> GenerateAsync(Guid taskItemId, CancellationToken cancellationToken = default);
}
