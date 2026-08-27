using MaterialFinderStudio.Models.Entities;

namespace MaterialFinderStudio.Providers.Llm;

public interface ILlmPromptLogWriter
{
    Task<LlmPromptLog> WriteAsync(LlmPromptLog promptLog, CancellationToken cancellationToken = default);
}
