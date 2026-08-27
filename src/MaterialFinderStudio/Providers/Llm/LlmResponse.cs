namespace MaterialFinderStudio.Providers.Llm;

public sealed record LlmResponse(
    bool IsSuccess,
    string? ResponseText,
    string? ModelName,
    string? ErrorMessage);
