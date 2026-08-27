namespace MaterialFinderStudio.Models.Dtos;

/// <summary>
/// Strict JSON scenario returned by the LLM: an ordered list of scenes. One
/// voiceover segment can own MULTIPLE scenes (multi-image per segment); each
/// scene names the contiguous narration portion it covers, and deterministic
/// timing (ScenarioSceneTimer) turns those portions into audio slices using the
/// segment's measured duration — never LLM-supplied seconds.
/// </summary>
public sealed class VideoScenarioDto
{
    public List<ScenarioSceneDto> Scenes { get; set; } = new();
}

public sealed class ScenarioSceneDto
{
    public int SceneNumber { get; set; }

    public int VoiceoverSegmentOrderIndex { get; set; }

    public Guid MaterialAssetId { get; set; }

    /// <summary>
    /// The exact contiguous portion of the owning segment's narration this scene
    /// covers. TextParts of one segment, in scene order, must reconstruct the
    /// full segment text. Null on legacy single-scene-per-segment payloads.
    /// </summary>
    public string? TextPart { get; set; }

    /// <summary>cut | fade — validated against this whitelist.</summary>
    public string Transition { get; set; } = "cut";

    public string? Note { get; set; }
}
