namespace MaterialFinderStudio.Models.Entities;

/// <summary>
/// One LLM-generated video scenario for a task: an ordered list of scenes, each
/// binding one <see cref="MaterialAsset"/> to one voiceover segment. The payload
/// is strict validated JSON; timing is added later by the planner (B6) from
/// real audio durations.
/// </summary>
public class VideoScenario
{
    public const string StatusDraft = "Draft";
    public const string StatusValid = "Valid";
    public const string StatusInvalid = "Invalid";

    public Guid Id { get; set; }

    public Guid TaskItemId { get; set; }

    public TaskItem? TaskItem { get; set; }

    /// <summary>Draft | Valid | Invalid.</summary>
    public string Status { get; set; } = StatusDraft;

    /// <summary>Canonical scenario JSON (the validated DTO), or the raw LLM response when parsing failed.</summary>
    public string JsonPayload { get; set; } = string.Empty;

    public string? ValidationErrors { get; set; }

    public string ModelName { get; set; } = string.Empty;

    public DateTime CreatedAtUtc { get; set; }
}
