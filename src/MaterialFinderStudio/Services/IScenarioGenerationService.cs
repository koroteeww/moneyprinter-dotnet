using MaterialFinderStudio.Models.Dtos;
using MaterialFinderStudio.Models.Entities;

namespace MaterialFinderStudio.Services;

/// <summary>Summary of one scenario generation run for a task.</summary>
public sealed record ScenarioGenerationResult(
    bool Success,
    string? ErrorMessage,
    Guid? ScenarioId,
    string? ValidationErrors,
    int SceneCount);

public interface IScenarioGenerationService
{
    /// <summary>
    /// Asks the LLM to bind the task's downloaded materials to its synthesized
    /// voiceover segments, validates the strict-JSON answer and persists a
    /// <c>VideoScenario</c> row (Valid or Invalid) plus the scenario.json artifact.
    /// </summary>
    Task<ScenarioGenerationResult> GenerateAsync(Guid taskItemId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Strict validation of a parsed scenario DTO against a task's real data.
/// Any violation is collected into the error list; there is no partial acceptance.
/// </summary>
public static class VideoScenarioValidator
{
    public static readonly IReadOnlyList<string> AllowedTransitions = new[] { "cut", "fade" };

    public static IReadOnlyList<string> Validate(
        VideoScenarioDto? scenario,
        IReadOnlyList<VoiceoverSegment> segments,
        IReadOnlyList<MaterialAsset> assets,
        Func<Guid, bool> assetFileExistsOnDisk)
    {
        var errors = new List<string>();

        if (scenario is null || scenario.Scenes.Count == 0)
        {
            errors.Add("Scenario contains no scenes.");
            return errors;
        }

        var segmentsByOrderIndex = segments.ToDictionary(segment => segment.OrderIndex);
        var segmentIndexes = segmentsByOrderIndex.Keys.ToHashSet();
        var coveredIndexes = new List<int>();
        var knownAssetIds = assets.Select(asset => asset.Id).ToHashSet();

        foreach (var scene in scenario.Scenes)
        {
            if (!segmentIndexes.Contains(scene.VoiceoverSegmentOrderIndex))
            {
                errors.Add($"Scene {scene.SceneNumber}: voiceoverSegmentOrderIndex {scene.VoiceoverSegmentOrderIndex} does not exist in this task's voiceover segments.");
            }
            else
            {
                coveredIndexes.Add(scene.VoiceoverSegmentOrderIndex);
            }

            if (scene.MaterialAssetId == Guid.Empty)
            {
                errors.Add($"Scene {scene.SceneNumber}: materialAssetId is empty.");
            }
            else if (!knownAssetIds.Contains(scene.MaterialAssetId))
            {
                errors.Add($"Scene {scene.SceneNumber}: materialAssetId {scene.MaterialAssetId} does not belong to this task's materials.");
            }
            else if (!assetFileExistsOnDisk(scene.MaterialAssetId))
            {
                errors.Add($"Scene {scene.SceneNumber}: material file for asset {scene.MaterialAssetId} does not exist on disk.");
            }

            var transition = scene.Transition?.Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(transition) || !AllowedTransitions.Contains(transition))
            {
                errors.Add($"Scene {scene.SceneNumber}: transition '{scene.Transition}' is not allowed (use cut or fade).");
            }
        }

        foreach (var missing in segmentIndexes.Except(coveredIndexes).OrderBy(index => index))
        {
            errors.Add($"Voiceover segment {missing} is not covered by any scene.");
        }

        // NOTE: textPart quality is deliberately NOT validated here. LLMs
        // occasionally wrap parts in quotes or tweak punctuation; failing the
        // whole scenario over that threw away perfectly good image bindings.
        // Instead, <see cref="ScenarioSceneTimer.AreTextPartsUsable"/> decides at
        // materialization time whether the parts are trustworthy enough to weight
        // the audio slices — otherwise it falls back to an equal split.

        return errors;
    }
}
