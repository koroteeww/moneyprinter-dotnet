using MaterialFinderStudio.Models.Enums;
using MaterialFinderStudio.ViewModels.Tasks;

namespace MaterialFinderStudio.Services;

public interface ITaskService
{
    Task<IReadOnlyList<TaskListItemVm>> GetAllAsync(CancellationToken cancellationToken = default);

    Task<TaskDetailsVm?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    Task<Guid> CreateAsync(TaskCreateVm model, CancellationToken cancellationToken = default);

    Task<bool> GenerateSearchTermsAsync(Guid taskItemId, CancellationToken cancellationToken = default);

    Task<int> CleanupOrphanMaterialAssetsAsync(Guid taskItemId, CancellationToken cancellationToken = default);

    Task<bool> UpsertSearchQueryAsync(Guid taskItemId, SearchQueryEditVm model, CancellationToken cancellationToken = default);

    Task<bool> DeleteSearchQueryAsync(Guid taskItemId, Guid searchQueryId, CancellationToken cancellationToken = default);

    Task<bool> SearchMaterialsAsync(Guid taskItemId, IReadOnlyCollection<string> providerNames, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ProviderMaterialCountVm>> GetProviderMaterialCountsAsync(Guid taskItemId, CancellationToken cancellationToken = default);

    Task<bool> UpdateMaterialReviewStatusAsync(Guid taskItemId, Guid materialAssetId, MaterialReviewStatus reviewStatus, CancellationToken cancellationToken = default);

    Task<ContentHashBackfillResult> BackfillContentHashesAsync(Guid taskItemId, CancellationToken cancellationToken = default);
}
