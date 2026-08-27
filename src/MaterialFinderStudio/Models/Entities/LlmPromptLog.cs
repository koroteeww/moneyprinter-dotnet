namespace MaterialFinderStudio.Models.Entities;

public class LlmPromptLog
{
    public Guid Id { get; set; }

    public Guid TaskItemId { get; set; }

    public TaskItem? TaskItem { get; set; }

    public string ProviderName { get; set; } = string.Empty;

    public string PromptText { get; set; } = string.Empty;

    public string? ResponseText { get; set; }

    public string? ModelName { get; set; }

    public string? OperationName { get; set; }

    public bool IsSuccess { get; set; }

    public string? ErrorMessage { get; set; }

    public DateTime CreatedAtUtc { get; set; }
}
