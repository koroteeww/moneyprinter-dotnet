using MaterialFinderStudio.Models.Dtos;

namespace MaterialFinderStudio.Services;

public interface IScriptGenerationService
{
    Task<ScriptGenerationResult?> GenerateAsync(Guid taskItemId, CancellationToken cancellationToken = default);
}
