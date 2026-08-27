using System.Text.Json;
using MaterialFinderStudio.Configuration;
using MaterialFinderStudio.Data;
using MaterialFinderStudio.Models.Dtos;
using MaterialFinderStudio.Models.Entities;
using MaterialFinderStudio.Providers.Llm;
using MaterialFinderStudio.Providers.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MaterialFinderStudio.Services;

public sealed class ScenarioGenerationService : IScenarioGenerationService
{
    private const string OperationName = "scenario.generate";
    private const string ProviderName = "system";
    private const int MaxValidationErrorsLength = 4000;

    private static readonly JsonSerializerOptions PayloadJsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly JsonSerializerOptions ArtifactJsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly AppDbContext _dbContext;
    private readonly ILlmClient _llmClient;
    private readonly ILlmPromptLogWriter _llmPromptLogWriter;
    private readonly IFileStorageService _fileStorageService;
    private readonly OpenAiOptions _openAiOptions;
    private readonly ScenarioOptions _scenarioOptions;
    private readonly ILogger<ScenarioGenerationService> _logger;

    public ScenarioGenerationService(
        AppDbContext dbContext,
        ILlmClient llmClient,
        ILlmPromptLogWriter llmPromptLogWriter,
        IFileStorageService fileStorageService,
        IOptions<OpenAiOptions> openAiOptions,
        IOptions<ScenarioOptions> scenarioOptions,
        ILogger<ScenarioGenerationService> logger)
    {
        _dbContext = dbContext;
        _llmClient = llmClient;
        _llmPromptLogWriter = llmPromptLogWriter;
        _fileStorageService = fileStorageService;
        _openAiOptions = openAiOptions.Value;
        _scenarioOptions = scenarioOptions.Value;
        _logger = logger;
    }

    public async Task<ScenarioGenerationResult> GenerateAsync(Guid taskItemId, CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("GenerateScenario started for task {TaskItemId}", taskItemId);

        // 1. Latest script draft + synthesized voiceover segments.
        var scriptDraft = await _dbContext.ScriptDrafts
            .AsNoTracking()
            .Where(script => script.TaskItemId == taskItemId)
            .OrderByDescending(script => script.Version)
            .FirstOrDefaultAsync(cancellationToken);

        var segments = await _dbContext.VoiceoverSegments
            .AsNoTracking()
            .Where(segment => segment.TaskItemId == taskItemId && segment.Status == VoiceoverSegment.StatusSynthesized)
            .OrderBy(segment => segment.OrderIndex)
            .ToListAsync(cancellationToken);

        if (scriptDraft is null || segments.Count == 0)
        {
            const string error = "No script draft and/or synthesized voiceover segments exist for this task. Generate a script and the voiceover first.";
            _logger.LogWarning("GenerateScenario aborted for task {TaskItemId}: {Error}", taskItemId, error);
            return new ScenarioGenerationResult(false, error, null, null, 0);
        }

        // 2. Materials of this task that were actually downloaded.
        var assets = await _dbContext.MaterialAssets
            .AsNoTracking()
            .Where(asset => asset.TaskItemId == taskItemId
                            && asset.LocalPath != null
                            && asset.LocalPath != string.Empty)
            .OrderBy(asset => asset.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        if (assets.Count == 0)
        {
            const string error = "No downloaded materials exist for this task. Search materials first.";
            _logger.LogWarning("GenerateScenario aborted for task {TaskItemId}: {Error}", taskItemId, error);
            return new ScenarioGenerationResult(false, error, null, null, 0);
        }

        // 3. Prompt (centralized here) + LLM call with prompt/response logging.
        var promptText = BuildPrompt(segments, assets, _scenarioOptions.TargetSceneDurationSeconds);
        var llmResponse = await _llmClient.ExecutePromptAsync(new LlmPromptRequest(
            taskItemId,
            ProviderName,
            OperationName,
            promptText,
            _openAiOptions.DefaultModel), cancellationToken);

        await _llmPromptLogWriter.WriteAsync(new LlmPromptLog
        {
            Id = Guid.NewGuid(),
            TaskItemId = taskItemId,
            ProviderName = ProviderName,
            OperationName = OperationName,
            PromptText = promptText,
            ResponseText = llmResponse.ResponseText,
            ModelName = llmResponse.ModelName,
            IsSuccess = llmResponse.IsSuccess,
            ErrorMessage = llmResponse.ErrorMessage,
            CreatedAtUtc = DateTime.UtcNow
        }, cancellationToken);

        var modelName = llmResponse.ModelName ?? _openAiOptions.DefaultModel;

        // 4. Parse + validate; persist either way so failures stay visible in the UI.
        VideoScenarioDto? parsed = null;
        var parseErrors = new List<string>();

        if (!llmResponse.IsSuccess || string.IsNullOrWhiteSpace(llmResponse.ResponseText))
        {
            parseErrors.Add(llmResponse.ErrorMessage ?? "LLM returned an empty response.");
        }
        else
        {
            try
            {
                parsed = JsonSerializer.Deserialize<VideoScenarioDto>(ExtractJson(llmResponse.ResponseText), PayloadJsonOptions);
                if (parsed is null)
                {
                    parseErrors.Add("LLM response deserialized to an empty scenario.");
                }
            }
            catch (JsonException ex)
            {
                parseErrors.Add($"LLM response is not valid scenario JSON: {ex.Message}");
            }
        }

        var validationErrors = parsed is null
            ? parseErrors
            : VideoScenarioValidator.Validate(parsed, segments, assets, assetId => FileExistsOnDisk(assets, assetId));

        var now = DateTime.UtcNow;
        var scenarioRow = new VideoScenario
        {
            Id = Guid.NewGuid(),
            TaskItemId = taskItemId,
            Status = validationErrors.Count == 0 ? VideoScenario.StatusValid : VideoScenario.StatusInvalid,
            JsonPayload = parsed is not null
                ? JsonSerializer.Serialize(parsed, ArtifactJsonOptions)
                : Truncate(llmResponse.ResponseText ?? string.Empty, MaxValidationErrorsLength),
            ValidationErrors = validationErrors.Count == 0 ? null : Truncate(string.Join(Environment.NewLine, validationErrors), MaxValidationErrorsLength),
            ModelName = modelName,
            CreatedAtUtc = now
        };

        _dbContext.VideoScenarios.Add(scenarioRow);
        await _dbContext.SaveChangesAsync(CancellationToken.None);

        if (validationErrors.Count > 0)
        {
            _logger.LogWarning("GenerateScenario produced an invalid scenario for task {TaskItemId}: {Errors}",
                taskItemId, scenarioRow.ValidationErrors);

            return new ScenarioGenerationResult(false, "The generated scenario failed validation.", scenarioRow.Id, scenarioRow.ValidationErrors, 0);
        }

        // 5. Persist artifact only for valid scenarios.
        var artifactPath = _fileStorageService.SaveTaskArtifact(taskItemId, "scenario.json", scenarioRow.JsonPayload);

        _logger.LogInformation("GenerateScenario finished for task {TaskItemId}: scenes={SceneCount} model={ModelName} artifact={ArtifactPath}",
            taskItemId, parsed!.Scenes.Count, modelName, artifactPath);

        return new ScenarioGenerationResult(true, null, scenarioRow.Id, null, parsed.Scenes.Count);
    }

    private static bool FileExistsOnDisk(IReadOnlyList<MaterialAsset> assets, Guid assetId)
    {
        var asset = assets.FirstOrDefault(candidate => candidate.Id == assetId);
        return asset is not null
            && !string.IsNullOrWhiteSpace(asset.LocalPath)
            && File.Exists(asset.LocalPath);
    }

    /// <summary>Scenes required for a segment of the given measured duration.</summary>
    internal static int ComputeRequiredSceneCount(double segmentDurationSeconds, double targetSceneDurationSeconds)
    {
        if (segmentDurationSeconds <= 0 || targetSceneDurationSeconds <= 0)
        {
            return 1;
        }

        return Math.Max(1, (int)Math.Ceiling(segmentDurationSeconds / targetSceneDurationSeconds));
    }

    internal static string BuildPrompt(
        IReadOnlyList<VoiceoverSegment> segments,
        IReadOnlyList<MaterialAsset> assets,
        double targetSceneDurationSeconds)
    {
        var builder = new System.Text.StringBuilder();
        builder.AppendLine("You build video scenarios: you split each voiceover segment into several scenes and bind every scene to one image material.");
        builder.AppendLine();
        builder.AppendLine("Voiceover segments (ordered). requiredScenes tells you exactly how many scenes each segment must produce:");
        foreach (var segment in segments)
        {
            // Full text is mandatory here: the model must quote contiguous
            // portions of it back as textPart, so truncation is not allowed.
            var text = segment.Text.Trim().ReplaceLineEndings(" ");
            var requiredScenes = ComputeRequiredSceneCount(segment.DurationSeconds ?? 0, targetSceneDurationSeconds);
            builder.AppendLine($"- orderIndex={segment.OrderIndex}, sceneNumber={segment.SceneNumber}, durationSeconds={(segment.DurationSeconds ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture)}, requiredScenes={requiredScenes}: {text}");
        }

        builder.AppendLine();
        builder.AppendLine("Available material assets:");
        foreach (var asset in assets)
        {
            var title = string.IsNullOrWhiteSpace(asset.Title) ? "(untitled)" : asset.Title.Trim();
            builder.AppendLine($"- id={asset.Id}, provider={asset.ProviderName}, reviewStatus={asset.ReviewStatus}, author=\"{asset.AuthorName}\", license={asset.LicenseType}, title=\"{title}\"");
        }

        builder.AppendLine();
        builder.AppendLine(@"Return strict JSON in exactly this format:
{""scenes"":[{""sceneNumber"":1,""voiceoverSegmentOrderIndex"":0,""materialAssetId"":""<guid>"",""textPart"":""exact portion of the segment narration this scene covers"",""transition"":""cut"",""note"":""why this image""}]}");
        builder.AppendLine();
        builder.AppendLine("Rules:");
        builder.AppendLine("- Every voiceover segment must be covered by EXACTLY its requiredScenes scenes (see the list above); never fewer, never more.");
        builder.AppendLine("- Scenes of one segment must be consecutive and follow the narration order.");
        builder.AppendLine("- textPart must be an exact contiguous portion of that segment's narration, copied verbatim. The textParts of a segment, read in scene order, must together reproduce the full narration. Never paraphrase, shorten or reorder words.");
        builder.AppendLine("- Every materialAssetId must be taken from the available assets list above.");
        builder.AppendLine("- Reuse of the same asset is allowed at most twice across the whole scenario.");
        builder.AppendLine("- Prefer assets with reviewStatus Approved or Favorite when they fit the content.");
        builder.AppendLine("- transition must be \"cut\" or \"fade\".");
        builder.AppendLine("- Output JSON only, no commentary.");

        return builder.ToString();
    }

    private static string ExtractJson(string text)
    {
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            throw new JsonException("LLM response did not contain a JSON object.");
        }

        return text[start..(end + 1)];
    }

    private static string Truncate(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength];
}
