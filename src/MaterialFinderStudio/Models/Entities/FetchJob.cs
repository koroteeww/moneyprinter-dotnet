namespace MaterialFinderStudio.Models.Entities;

/// <summary>
/// A persisted, retryable background job. Survives app restarts; transient
/// failures are retried with exponential backoff, permanent failures end as a
/// single failed row with the error visible in the UI.
/// </summary>
public class FetchJob
{
    public const string StatusPending = "Pending";
    public const string StatusRunning = "Running";
    public const string StatusSucceeded = "Succeeded";
    public const string StatusFailed = "Failed";

    public Guid Id { get; set; }

    public Guid TaskItemId { get; set; }

    public TaskItem? TaskItem { get; set; }

    /// <summary>One of the <see cref="FetchJobKinds"/> values.</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>Kind-specific JSON payload, e.g. {"providerNames":["pexels","pixabay"]}.</summary>
    public string PayloadJson { get; set; } = "{}";

    public string Status { get; set; } = StatusPending;

    public int Attempts { get; set; }

    public int MaxAttempts { get; set; } = 3;

    public string? LastError { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }

    public DateTime? StartedAtUtc { get; set; }

    public DateTime? FinishedAtUtc { get; set; }

    /// <summary>Earliest time the job may run again (retry backoff).</summary>
    public DateTime RunAfterUtc { get; set; }
}

public static class FetchJobKinds
{
    public const string GenerateScript = "generate-script";
    public const string GenerateSearchTerms = "generate-search-terms";
    public const string SearchMaterials = "search-materials";
    public const string GenerateVoiceover = "generate-voiceover";
    public const string GenerateScenario = "generate-scenario";
    public const string RenderVideo = "render-video";
}
