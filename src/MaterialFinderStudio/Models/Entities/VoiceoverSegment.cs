namespace MaterialFinderStudio.Models.Entities;

/// <summary>
/// One synthesized audio piece of a task's voiceover. A voiceover consists of
/// many segments ordered by <see cref="OrderIndex"/> within a task.
/// </summary>
public class VoiceoverSegment
{
    public const string StatusPending = "Pending";
    public const string StatusSynthesized = "Synthesized";
    public const string StatusFailed = "Failed";

    public Guid Id { get; set; }

    public Guid TaskItemId { get; set; }

    public TaskItem? TaskItem { get; set; }

    public Guid? ScriptDraftId { get; set; }

    public ScriptDraft? ScriptDraft { get; set; }

    /// <summary>1-based scene number; 0 = un-scened script.</summary>
    public int SceneNumber { get; set; }

    public int OrderIndex { get; set; }

    public string Text { get; set; } = string.Empty;

    public string? AudioFilePath { get; set; }

    /// <summary>Measured from the produced audio file, never guessed.</summary>
    public double? DurationSeconds { get; set; }

    public string? TtsProviderName { get; set; }

    public string? ModelName { get; set; }

    public string VoiceName { get; set; } = string.Empty;

    /// <summary>Pending | Synthesized | Failed.</summary>
    public string Status { get; set; } = StatusPending;

    public string? ErrorMessage { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }
}
