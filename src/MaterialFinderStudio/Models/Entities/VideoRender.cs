namespace MaterialFinderStudio.Models.Entities;

/// <summary>
/// One ffmpeg render attempt for a task: the exact planned arguments, the
/// process outcome and the produced output file. Created by slice B7.
/// </summary>
public class VideoRender
{
    public const string StatusPending = "Pending";
    public const string StatusRunning = "Running";
    public const string StatusSucceeded = "Succeeded";
    public const string StatusFailed = "Failed";

    public Guid Id { get; set; }

    public Guid TaskItemId { get; set; }

    public TaskItem? TaskItem { get; set; }

    /// <summary>Null for failure rows created before a scenario could be resolved.</summary>
    public Guid? ScenarioId { get; set; }

    public VideoScenario? Scenario { get; set; }

    /// <summary>Pending | Running | Succeeded | Failed.</summary>
    public string Status { get; set; } = StatusPending;

    /// <summary>Canonical JSON array of the exact ffmpeg arguments that were (or would be) run.</summary>
    public string FfmpegArgumentsJson { get; set; } = string.Empty;

    public string? OutputFilePath { get; set; }

    public long? FileSizeBytes { get; set; }

    /// <summary>Planned total duration of the output video, in seconds.</summary>
    public double? TotalDurationSeconds { get; set; }

    /// <summary>Tail of ffmpeg stderr on failure.</summary>
    public string? ErrorMessage { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime? StartedAtUtc { get; set; }

    public DateTime? FinishedAtUtc { get; set; }
}
