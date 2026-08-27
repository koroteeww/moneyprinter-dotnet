using System.Text.Json;
using MaterialFinderStudio.Configuration;
using MaterialFinderStudio.Data;
using MaterialFinderStudio.Models.Dtos;
using MaterialFinderStudio.Models.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MaterialFinderStudio.Services;

/// <summary>Result of turning a persisted Valid scenario into planned scenes.</summary>
public sealed record ScenarioMaterializationResult(
    bool Success,
    IReadOnlyList<PlannedScene> Scenes,
    string? Error);

/// <summary>Result of materializing a scenario AND planning the ffmpeg command.</summary>
public sealed record FfmpegPlanResult(bool Success, FfmpegPlan? Plan, string? Error);

public interface IScenarioMaterializer
{
    /// <summary>
    /// Loads the latest Valid scenario of the task, joins its scenes to the
    /// synthesized voiceover segments and downloaded material assets, verifies
    /// every referenced file still exists on disk and returns ordered
    /// <see cref="PlannedScene"/>s with duration = segment duration + padding.
    /// </summary>
    Task<ScenarioMaterializationResult> BuildPlannedScenesAsync(Guid taskItemId, CancellationToken cancellationToken = default);

    /// <summary>Convenience wrapper: materialize scenes, then plan the ffmpeg command.</summary>
    Task<FfmpegPlanResult> BuildPlanAsync(Guid taskItemId, string outputFilePath, CancellationToken cancellationToken = default);
}

/// <summary>
/// Bridge from database rows (VideoScenario + VoiceoverSegment + MaterialAsset)
/// to the pure <see cref="IFfmpegCommandPlanner"/> (slice B6). All timing comes
/// from measured audio durations plus configured padding — never LLM guesses.
/// If anything is missing, one aggregate error lists every problem at once.
/// </summary>
public sealed class ScenarioMaterializer : IScenarioMaterializer
{
    private static readonly JsonSerializerOptions PayloadJsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly AppDbContext _dbContext;
    private readonly IFfmpegCommandPlanner _planner;
    private readonly RenderOptions _renderOptions;
    private readonly ScenarioOptions _scenarioOptions;
    private readonly ILogger<ScenarioMaterializer> _logger;

    public ScenarioMaterializer(
        AppDbContext dbContext,
        IFfmpegCommandPlanner planner,
        IOptions<RenderOptions> renderOptions,
        IOptions<ScenarioOptions> scenarioOptions,
        ILogger<ScenarioMaterializer> logger)
    {
        _dbContext = dbContext;
        _planner = planner;
        _renderOptions = renderOptions.Value;
        _scenarioOptions = scenarioOptions.Value;
        _logger = logger;
    }

    public async Task<ScenarioMaterializationResult> BuildPlannedScenesAsync(Guid taskItemId, CancellationToken cancellationToken = default)
    {
        var scenario = await _dbContext.VideoScenarios
            .AsNoTracking()
            .Where(item => item.TaskItemId == taskItemId && item.Status == VideoScenario.StatusValid)
            .OrderByDescending(item => item.CreatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);

        if (scenario is null)
        {
            const string error = "No Valid scenario exists for this task. Generate a scenario first.";
            _logger.LogWarning("Materialize aborted for task {TaskItemId}: {Error}", taskItemId, error);
            return new ScenarioMaterializationResult(false, Array.Empty<PlannedScene>(), error);
        }

        VideoScenarioDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<VideoScenarioDto>(scenario.JsonPayload, PayloadJsonOptions);
        }
        catch (JsonException exception)
        {
            var error = $"Stored scenario payload for task {taskItemId} is not parseable: {exception.Message}";
            _logger.LogWarning("Materialize aborted for task {TaskItemId}: {Error}", taskItemId, error);
            return new ScenarioMaterializationResult(false, Array.Empty<PlannedScene>(), error);
        }

        if (dto?.Scenes is not { Count: > 0 })
        {
            const string error = "Stored scenario contains no scenes.";
            _logger.LogWarning("Materialize aborted for task {TaskItemId}: {Error}", taskItemId, error);
            return new ScenarioMaterializationResult(false, Array.Empty<PlannedScene>(), error);
        }

        var segments = await _dbContext.VoiceoverSegments
            .AsNoTracking()
            .Where(segment => segment.TaskItemId == taskItemId && segment.Status == VoiceoverSegment.StatusSynthesized)
            .ToListAsync(cancellationToken);
        var segmentsByOrderIndex = segments.ToDictionary(segment => segment.OrderIndex);

        var assetIds = dto.Scenes.Select(sceneDto => sceneDto.MaterialAssetId).Distinct().ToList();
        var assets = await _dbContext.MaterialAssets
            .AsNoTracking()
            .Where(asset => assetIds.Contains(asset.Id))
            .ToDictionaryAsync(asset => asset.Id, cancellationToken);

        var errors = new List<string>();
        var plannedScenes = new List<PlannedScene>();

        // Scenes are grouped per voiceover segment: every scene of a segment plays
        // its own slice of the SAME mp3, so the images change while one continuous
        // audio file runs. Slice boundaries come from measured audio duration and
        // textPart weights only — never from LLM-supplied seconds.
        foreach (var segmentGroup in dto.Scenes
                     .GroupBy(sceneDto => sceneDto.VoiceoverSegmentOrderIndex)
                     .OrderBy(group => group.Key))
        {
            var orderedScenes = segmentGroup.OrderBy(sceneDto => sceneDto.SceneNumber).ToList();

            if (!segmentsByOrderIndex.TryGetValue(segmentGroup.Key, out var segment))
            {
                errors.AddRange(orderedScenes.Select(sceneDto =>
                    $"Scene {sceneDto.SceneNumber}: no synthesized voiceover segment with OrderIndex {segmentGroup.Key}."));
                continue;
            }

            if (string.IsNullOrEmpty(segment.AudioFilePath))
            {
                errors.AddRange(orderedScenes.Select(sceneDto =>
                    $"Scene {sceneDto.SceneNumber}: voiceover segment {segment.OrderIndex} has no audio file path."));
                continue;
            }

            if (segment.DurationSeconds is not { } segmentDuration || segmentDuration <= 0)
            {
                errors.AddRange(orderedScenes.Select(sceneDto =>
                    $"Scene {sceneDto.SceneNumber}: voiceover segment {segment.OrderIndex} has no measured duration."));
                continue;
            }

            // Char-length weights when the quoted narration parts reconstruct the
            // segment text; equal split otherwise (legacy payloads and sloppy LLM
            // quoting both land here — timing stays correct either way).
            var weights = ScenarioSceneTimer.AreTextPartsUsable(
                    segment.Text,
                    orderedScenes.Select(sceneDto => sceneDto.TextPart).ToList())
                ? orderedScenes.Select(sceneDto => (double)sceneDto.TextPart!.Trim().Length).ToList()
                : orderedScenes.Select(_ => 1d).ToList();

            if (!ScenarioSceneTimer.TrySlice(
                    segmentDuration,
                    weights,
                    _scenarioOptions.MinSceneDurationSeconds,
                    out var slices,
                    out var sliceError))
            {
                errors.Add($"Voiceover segment {segment.OrderIndex}: could not compute scene timings. {sliceError}");
                continue;
            }

            for (var sceneIndexInSegment = 0; sceneIndexInSegment < orderedScenes.Count; sceneIndexInSegment++)
            {
                var sceneDto = orderedScenes[sceneIndexInSegment];
                var slice = slices[sceneIndexInSegment];

                if (!assets.TryGetValue(sceneDto.MaterialAssetId, out var asset) || string.IsNullOrEmpty(asset.LocalPath))
                {
                    errors.Add(
                        $"Scene {sceneDto.SceneNumber}: material asset {sceneDto.MaterialAssetId} was not found or has no local file.");
                    continue;
                }

                // The configured padding extends only the LAST scene of each
                // segment so inter-segment pacing matches the old behaviour.
                var isLastSceneOfSegment = sceneIndexInSegment == orderedScenes.Count - 1;
                var durationSeconds = slice.DurationSeconds
                    + (isLastSceneOfSegment ? _renderOptions.ScenePaddingSeconds : 0);

                plannedScenes.Add(new PlannedScene(
                    sceneDto.SceneNumber,
                    asset.LocalPath,
                    segment.AudioFilePath,
                    durationSeconds,
                    sceneDto.Transition,
                    slice.StartSeconds,
                    slice.EndSeconds));
            }
        }

        // Re-verify every referenced file at plan time; report ALL missing files
        // in one aggregate error so the user fixes everything in one pass.
        var missingFiles = plannedScenes
            .SelectMany(scene => new[] { scene.ImagePath, scene.AudioPath })
            .Where(path => !File.Exists(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (missingFiles.Count > 0)
        {
            errors.Add("Missing files on disk: " + Environment.NewLine + string.Join(Environment.NewLine, missingFiles));
        }

        if (errors.Count > 0)
        {
            var aggregateError = string.Join(Environment.NewLine, errors);
            _logger.LogWarning("Materialize failed for task {TaskItemId}:{NewLine}{Error}", taskItemId, Environment.NewLine, aggregateError);
            return new ScenarioMaterializationResult(false, Array.Empty<PlannedScene>(), aggregateError);
        }

        _logger.LogInformation(
            "Materialized {SceneCount} scenes for task {TaskItemId}, total duration {TotalDuration:F3}s",
            plannedScenes.Count,
            taskItemId,
            plannedScenes.Sum(scene => scene.DurationSeconds));

        return new ScenarioMaterializationResult(true, plannedScenes, null);
    }

    public async Task<FfmpegPlanResult> BuildPlanAsync(Guid taskItemId, string outputFilePath, CancellationToken cancellationToken = default)
    {
        var materialization = await BuildPlannedScenesAsync(taskItemId, cancellationToken);
        if (!materialization.Success)
        {
            return new FfmpegPlanResult(false, null, materialization.Error);
        }

        try
        {
            var plan = _planner.Plan(materialization.Scenes, outputFilePath);
            return new FfmpegPlanResult(true, plan, null);
        }
        catch (ArgumentException exception)
        {
            var error = $"ffmpeg planning failed: {exception.Message}";
            _logger.LogWarning("Planning failed for task {TaskItemId}: {Error}", taskItemId, error);
            return new FfmpegPlanResult(false, null, error);
        }
    }
}
