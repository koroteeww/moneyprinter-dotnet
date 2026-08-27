namespace MaterialFinderStudio.ViewModels.Tasks;

public class TaskDetailsVm
{
    public Guid Id { get; set; }

    public string Topic { get; set; } = string.Empty;

    public string Status { get; set; } = string.Empty;

    public string? Notes { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime? UpdatedAtUtc { get; set; }

    public DateTime? CompletedAtUtc { get; set; }

    public IReadOnlyList<SearchQueryEditVm> SearchQueries { get; set; } = Array.Empty<SearchQueryEditVm>();

    public IReadOnlyList<ScriptDraftVm> ScriptDrafts { get; set; } = Array.Empty<ScriptDraftVm>();

    public IReadOnlyList<MaterialAssetVm> MaterialAssets { get; set; } = Array.Empty<MaterialAssetVm>();

    public IReadOnlyList<ProviderSelectionVm> Providers { get; set; } = Array.Empty<ProviderSelectionVm>();

    public IReadOnlyList<ProviderMaterialCountVm> ProviderMaterialCounts { get; set; } = Array.Empty<ProviderMaterialCountVm>();

    public IReadOnlyList<TaskDiagnosticEntryVm> Diagnostics { get; set; } = Array.Empty<TaskDiagnosticEntryVm>();

    public IReadOnlyList<FetchJobVm> FetchJobs { get; set; } = Array.Empty<FetchJobVm>();

    public IReadOnlyList<VoiceoverSegmentVm> VoiceoverSegments { get; set; } = Array.Empty<VoiceoverSegmentVm>();

    public IReadOnlyList<VideoRenderVm> VideoRenders { get; set; } = Array.Empty<VideoRenderVm>();

    /// <summary>
    /// Attribution list for the latest Succeeded render (null when no render
    /// has succeeded yet). Includes warnings for assets with incomplete
    /// license metadata — they are listed, never silently dropped.
    /// </summary>
    public AttributionVm? LatestRenderAttribution { get; set; }

    /// <summary>True when the configured ffmpeg binary answered "ffmpeg -version".</summary>
    public bool IsFfmpegAvailable { get; set; }

    /// <summary>First line of "ffmpeg -version" output, or null when unavailable.</summary>
    public string? FfmpegVersion { get; set; }

    /// <summary>Latest generated video scenario, or null when none exists yet.</summary>
    public ScenarioVm? Scenario { get; set; }

    /// <summary>Total duration of all synthesized segments, in seconds.</summary>
    public double VoiceoverTotalDurationSeconds => VoiceoverSegments
        .Where(segment => segment.DurationSeconds.HasValue)
        .Sum(segment => segment.DurationSeconds!.Value);

    /// <summary>True while at least one job is Pending or Running (drives auto-refresh).</summary>
    public bool HasActiveJobs => FetchJobs.Any(job => job.Status is "Pending" or "Running");

    /// <summary>True when at least one script draft exists.</summary>
    public bool HasScript => ScriptDrafts.Count > 0;

    /// <summary>True when a Valid scenario exists (prerequisite for rendering).</summary>
    public bool HasValidScenario => Scenario is { Status: "Valid" };

    /// <summary>The newest render row, or null when none exists yet.</summary>
    public VideoRenderVm? LatestRender => VideoRenders.Count > 0 ? VideoRenders[0] : null;

    /// <summary>
    /// Computes the pipeline step strip: Script → Search Terms → Materials →
    /// Voiceover → Scenario → Render. Pure function over this VM's collections,
    /// so it is directly unit-testable without a database.
    /// </summary>
    public IReadOnlyList<PipelineStepVm> GetPipelineSteps()
    {
        var steps = new List<PipelineStepVm>(6);

        var scriptDone = ScriptDrafts.Count > 0;
        steps.Add(new PipelineStepVm(
            "Script",
            scriptDone ? PipelineStepState.Done : StateFromJob("generate-script"),
            "card-script",
            Detail: scriptDone ? $"{ScriptDrafts.Count} draft(s)" : null));

        var termsDone = SearchQueries.Count > 0;
        steps.Add(new PipelineStepVm(
            "Search Terms",
            termsDone ? PipelineStepState.Done : StateFromJob("generate-search-terms"),
            "card-terms",
            Detail: termsDone ? $"{SearchQueries.Count} query(ies)" : null));

        var approvedCount = MaterialAssets.Count(asset => asset.ReviewStatus == "Approved");
        var materialsState = approvedCount > 0
            ? PipelineStepState.Done
            : (MaterialAssets.Count > 0 ? PipelineStepState.NotStarted : StateFromJob("search-materials"));
        steps.Add(new PipelineStepVm(
            "Materials",
            materialsState,
            "card-materials",
            Detail: $"{approvedCount} approved / {MaterialAssets.Count} saved"));

        string voiceoverDetail;
        PipelineStepState voiceoverState;
        if (VoiceoverSegments.Count == 0)
        {
            voiceoverState = StateFromJob("generate-voiceover");
            voiceoverDetail = "no segments";
        }
        else if (VoiceoverSegments.All(segment => segment.Status == "Synthesized"))
        {
            voiceoverState = PipelineStepState.Done;
            voiceoverDetail = $"all {VoiceoverSegments.Count} synthesized";
        }
        else if (VoiceoverSegments.Any(segment => segment.Status == "Failed"))
        {
            voiceoverState = PipelineStepState.Failed;
            voiceoverDetail = $"{VoiceoverSegments.Count(segment => segment.Status == "Failed")} failed";
        }
        else
        {
            voiceoverState = PipelineStepState.InProgress;
            voiceoverDetail = $"{VoiceoverSegments.Count(segment => segment.Status == "Synthesized")}/{VoiceoverSegments.Count} synthesized";
        }

        steps.Add(new PipelineStepVm("Voiceover", voiceoverState, "card-voiceover", voiceoverDetail));

        var scenarioState = Scenario switch
        {
            null => StateFromJob("generate-scenario"),
            { Status: "Valid" } => PipelineStepState.Done,
            { Status: "Invalid" } => PipelineStepState.Failed,
            _ => PipelineStepState.InProgress
        };

        steps.Add(new PipelineStepVm(
            "Scenario",
            scenarioState,
            "card-scenario",
            Detail: Scenario is null ? null : $"{Scenario.Scenes.Count} scene(s)"));

        var latestRender = LatestRender;
        var renderState = latestRender?.Status switch
        {
            null => PipelineStepState.NotStarted,
            "Succeeded" => PipelineStepState.Done,
            "Failed" => PipelineStepState.Failed,
            "Running" or "Pending" => PipelineStepState.InProgress,
            _ => PipelineStepState.NotStarted
        };

        steps.Add(new PipelineStepVm("Render", renderState, "card-render"));

        return steps;
    }

    /// <summary>
    /// Maps the latest job of the given kind to a step state: Done when it
    /// succeeded, Failed when its last attempt failed, InProgress while it is
    /// queued/running, NotStarted when no such job exists.
    /// </summary>
    private PipelineStepState StateFromJob(string kind)
    {
        var job = FetchJobs.FirstOrDefault(candidate => candidate.Kind == kind);
        if (job is null)
        {
            return PipelineStepState.NotStarted;
        }

        return job.Status switch
        {
            "Succeeded" => PipelineStepState.Done,
            "Failed" => PipelineStepState.Failed,
            "Pending" or "Running" => PipelineStepState.InProgress,
            _ => PipelineStepState.NotStarted
        };
    }
}

/// <summary>State of one pipeline strip step.</summary>
public enum PipelineStepState
{
    NotStarted,
    InProgress,
    Done,
    Failed
}

public sealed record PipelineStepVm(
    string Name,
    PipelineStepState State,
    string AnchorId,
    string? Detail = null);

/// <summary>Attribution list of a rendered video plus compliance warnings.</summary>
public class AttributionVm
{
    public Guid VideoRenderId { get; set; }

    public IReadOnlyList<string> Blocks { get; set; } = Array.Empty<string>();

    public IReadOnlyList<AttributionWarningVm> Warnings { get; set; } = Array.Empty<AttributionWarningVm>();
}

public class AttributionWarningVm
{
    public Guid AssetId { get; set; }

    public string Title { get; set; } = string.Empty;

    public IReadOnlyList<string> MissingFields { get; set; } = Array.Empty<string>();
}

public class FetchJobVm
{
    public Guid Id { get; set; }

    public string Kind { get; set; } = string.Empty;

    public string Status { get; set; } = string.Empty;

    public int Attempts { get; set; }

    public int MaxAttempts { get; set; }

    public string? LastError { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime? FinishedAtUtc { get; set; }
}

public class SearchQueryEditVm
{
    public Guid QueryId { get; set; }

    public string QueryType { get; set; } = string.Empty;

    public string Text { get; set; } = string.Empty;

    public int SortOrder { get; set; }

    public bool IsEditing { get; set; }

    public bool IsNew { get; set; }
}

public class ScriptDraftVm
{
    public Guid Id { get; set; }

    public int Version { get; set; }

    public string Title { get; set; } = string.Empty;

    public string? Content { get; set; }

    public string? SourceSummary { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime? UpdatedAtUtc { get; set; }
}

public class MaterialAssetVm
{
    public Guid Id { get; set; }

    public string ProviderName { get; set; } = string.Empty;

    public string? SourceName { get; set; }

    public string AssetId { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string? SourceUrl { get; set; }

    public string? AuthorName { get; set; }

    public string? LicenseType { get; set; }

    public string? AttributionText { get; set; }

    public string? LocalPath { get; set; }

    public string? Description { get; set; }

    public int? Width { get; set; }

    public int? Height { get; set; }

    public string? ReviewStatusLabel { get; set; }

    public string ReviewStatus { get; set; } = string.Empty;

    public DateTime CreatedAtUtc { get; set; }
}

public class ProviderSelectionVm
{
    public string Name { get; set; } = string.Empty;

    public string SourceName { get; set; } = string.Empty;

    public bool IsSelected { get; set; }
}

public class ProviderMaterialCountVm
{
    public string ProviderName { get; set; } = string.Empty;

    public int MaterialCount { get; set; }

    public bool IsSearchBlocked => MaterialCount > 10;
}

public class VoiceoverSegmentVm
{
    public Guid Id { get; set; }

    public int OrderIndex { get; set; }

    public int SceneNumber { get; set; }

    /// <summary>First ~160 characters of the segment text.</summary>
    public string TextPreview { get; set; } = string.Empty;

    public string Status { get; set; } = string.Empty;

    public double? DurationSeconds { get; set; }

    public string? AudioFilePath { get; set; }

    public string? ErrorMessage { get; set; }

    /// <summary>TTS provider that synthesized this segment ("openai", "mimo", …).</summary>
    public string? TtsProviderName { get; set; }

    /// <summary>TTS model used for this segment.</summary>
    public string? ModelName { get; set; }

    /// <summary>Voice used for this segment.</summary>
    public string VoiceName { get; set; } = string.Empty;

    /// <summary>File name only, used to build the /Tasks/Audio URL.</summary>
    public string? AudioFileName => string.IsNullOrWhiteSpace(AudioFilePath) ? null : Path.GetFileName(AudioFilePath);
}

public class VideoRenderVm
{
    public Guid Id { get; set; }

    /// <summary>Pending | Running | Succeeded | Failed.</summary>
    public string Status { get; set; } = string.Empty;

    public string? OutputFilePath { get; set; }

    /// <summary>File name only, used to build the video player / download URLs.</summary>
    public string? FileName { get; set; }

    public long? FileSizeBytes { get; set; }

    public double? TotalDurationSeconds { get; set; }

    public string? ErrorMessage { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime? FinishedAtUtc { get; set; }
}

public class TaskDiagnosticEntryVm
{
    public string Category { get; set; } = string.Empty;

    public string Message { get; set; } = string.Empty;

    public string? Level { get; set; }

    public DateTime? OccurredAtUtc { get; set; }
}

public class ScenarioVm
{
    public Guid Id { get; set; }

    /// <summary>Draft | Valid | Invalid.</summary>
    public string Status { get; set; } = string.Empty;

    public string? ValidationErrors { get; set; }

    public string ModelName { get; set; } = string.Empty;

    public DateTime CreatedAtUtc { get; set; }

    public IReadOnlyList<ScenarioSceneVm> Scenes { get; set; } = Array.Empty<ScenarioSceneVm>();
}

public class ScenarioSceneVm
{
    public int SceneNumber { get; set; }

    public int VoiceoverSegmentOrderIndex { get; set; }

    public Guid MaterialAssetId { get; set; }

    public string Transition { get; set; } = string.Empty;

    public string? Note { get; set; }

    /// <summary>Portion of the segment narration this scene covers, when provided.</summary>
    public string? TextPartPreview { get; set; }

    /// <summary>Preview of the bound voiceover segment text.</summary>
    public string SegmentTextPreview { get; set; } = string.Empty;

    /// <summary>Deterministic slice length inside the segment audio (padding excluded). Null when timing could not be computed.</summary>
    public double? EstimatedDurationSeconds { get; set; }

    public string? MaterialTitle { get; set; }

    public string? MaterialProviderName { get; set; }

    public string? ReviewStatus { get; set; }

    /// <summary>File name only, used to build the /Tasks/Material URL. Null when the file is missing on disk.</summary>
    public string? MaterialFileName { get; set; }
}
