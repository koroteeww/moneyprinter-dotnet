namespace MaterialFinderStudio.Models.Entities;

public class ScriptDraft
{
    public Guid Id { get; set; }

    public Guid TaskItemId { get; set; }

    public TaskItem? TaskItem { get; set; }

    public int Version { get; set; }

    public string Title { get; set; } = string.Empty;

    public string? Content { get; set; }

    public string? SourceSummary { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime? UpdatedAtUtc { get; set; }
}
