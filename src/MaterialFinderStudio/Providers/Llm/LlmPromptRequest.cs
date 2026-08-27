namespace MaterialFinderStudio.Providers.Llm;

public sealed record LlmPromptRequest(
    Guid? TaskItemId,
    string ProviderName,
    string OperationName,
    string PromptText,
    string? ModelName = null);
