namespace MaterialFinderStudio.Providers.Llm;

public interface ILlmClient
{
    Task<LlmResponse> ExecutePromptAsync(LlmPromptRequest request, CancellationToken cancellationToken = default);
}
