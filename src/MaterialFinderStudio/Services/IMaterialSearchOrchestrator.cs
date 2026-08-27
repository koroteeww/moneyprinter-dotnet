namespace MaterialFinderStudio.Services;

public interface IMaterialSearchOrchestrator
{
    Task<bool> SearchAsync(Guid taskItemId, IReadOnlyCollection<string>? providerNames = null, CancellationToken cancellationToken = default);
}
