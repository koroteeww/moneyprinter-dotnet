using MaterialFinderStudio.Models.Enums;
using TaskStatus = MaterialFinderStudio.Models.Enums.TaskStatus;

namespace MaterialFinderStudio.Models.Entities;

public class TaskItem
{
    public Guid Id { get; set; }
    
    public string Name { get; set; } = string.Empty;

   
    public string? Description { get; set; }

    public TaskStatus Status { get; set; } = TaskStatus.Draft;

    public DateTime CreatedAtUtc { get; set; }

    public DateTime? UpdatedAtUtc { get; set; }

    public DateTime? CompletedAtUtc { get; set; }

    public ICollection<ScriptDraft> ScriptDrafts { get; set; } = new List<ScriptDraft>();

    public ICollection<SearchQuery> SearchQueries { get; set; } = new List<SearchQuery>();

    public ICollection<ProviderSearchRun> ProviderSearchRuns { get; set; } = new List<ProviderSearchRun>();

    public ICollection<MaterialAsset> MaterialAssets { get; set; } = new List<MaterialAsset>();

    public ICollection<LlmPromptLog> LlmPromptLogs { get; set; } = new List<LlmPromptLog>();
}
