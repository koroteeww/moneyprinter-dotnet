using System.Text.Json;
using System.Text.RegularExpressions;
using MaterialFinderStudio.Configuration;
using MaterialFinderStudio.Data;
using MaterialFinderStudio.Models.Entities;
using MaterialFinderStudio.Providers.Llm;
using MaterialFinderStudio.Providers.Storage;
using MaterialFinderStudio.Providers.Tts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MaterialFinderStudio.Services;

public sealed class VoiceoverGenerationService : IVoiceoverGenerationService
{
    private const string OperationName = "tts.synthesize";

    private static readonly JsonSerializerOptions ArtifactJsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly AppDbContext _dbContext;
    private readonly ITtsProviderResolver _ttsProviderResolver;
    private readonly IScriptSegmenter _scriptSegmenter;
    private readonly IFileStorageService _fileStorageService;
    private readonly ILlmPromptLogWriter _llmPromptLogWriter;
    private readonly TtsOptions _ttsOptions;
    private readonly ILogger<VoiceoverGenerationService> _logger;

    public VoiceoverGenerationService(
        AppDbContext dbContext,
        ITtsProviderResolver ttsProviderResolver,
        IScriptSegmenter scriptSegmenter,
        IFileStorageService fileStorageService,
        ILlmPromptLogWriter llmPromptLogWriter,
        IOptions<TtsOptions> ttsOptions,
        ILogger<VoiceoverGenerationService> logger)
    {
        _dbContext = dbContext;
        _ttsProviderResolver = ttsProviderResolver;
        _scriptSegmenter = scriptSegmenter;
        _fileStorageService = fileStorageService;
        _llmPromptLogWriter = llmPromptLogWriter;
        _ttsOptions = ttsOptions.Value;
        _logger = logger;
    }

    public async Task<VoiceoverGenerationResult> GenerateAsync(Guid taskItemId, bool force = false, CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("GenerateVoiceover started for task {TaskItemId} (force={Force})", taskItemId, force);

        // 1. Latest script draft by Version desc.
        var scriptDraft = await _dbContext.ScriptDrafts
            .AsNoTracking()
            .Where(script => script.TaskItemId == taskItemId)
            .OrderByDescending(script => script.Version)
            .FirstOrDefaultAsync(cancellationToken);

        if (scriptDraft is null || string.IsNullOrWhiteSpace(scriptDraft.Content))
        {
            _logger.LogWarning("GenerateVoiceover aborted for task {TaskItemId}: no script draft exists yet", taskItemId);
            return new VoiceoverGenerationResult(false, "No script draft exists for this task. Generate a script first.", 0, 0, 0, 0);
        }

        // 2. Resolve the TTS provider.
        var provider = _ttsProviderResolver.Resolve();
        if (provider is null)
        {
            const string error = "No TTS provider configured: set Tts:Provider in configuration to a registered provider name.";
            _logger.LogError("GenerateVoiceover failed for task {TaskItemId}: {Error}", taskItemId, error);
            return new VoiceoverGenerationResult(false, error, 0, 0, 0, 0);
        }

        // 3. Segment the script.
        var maxCharacters = _ttsOptions.MaxCharactersPerSegment > 0 ? _ttsOptions.MaxCharactersPerSegment : 4000;
        var minCharacters = Math.Min(_ttsOptions.MinCharactersPerSegment > 0 ? _ttsOptions.MinCharactersPerSegment : 200, maxCharacters);
        var segments = _scriptSegmenter.Segment(scriptDraft.Content, null, maxCharacters, minCharacters);

        if (segments.Count == 0)
        {
            _logger.LogWarning("GenerateVoiceover aborted for task {TaskItemId}: script segmented into zero pieces", taskItemId);
            return new VoiceoverGenerationResult(false, "Script is empty after segmentation.", 0, 0, 0, 0);
        }

        // 4. Upsert VoiceoverSegment rows and persist BEFORE any synthesis (crash-safe).
        var now = DateTime.UtcNow;
        var existingRows = await _dbContext.VoiceoverSegments
            .Where(segment => segment.TaskItemId == taskItemId)
            .ToListAsync(cancellationToken);

        var existingByOrderIndex = existingRows.ToDictionary(row => row.OrderIndex);
        var pendingRows = new List<VoiceoverSegment>();
        var keptUnchanged = 0;

        foreach (var segment in segments)
        {
            if (existingByOrderIndex.TryGetValue(segment.OrderIndex, out var row) && row.Text == segment.Text)
            {
                row.SceneNumber = segment.SceneNumber;
                row.ScriptDraftId = scriptDraft.Id;
                row.UpdatedAtUtc = now;

                if (force || row.Status != VoiceoverSegment.StatusSynthesized)
                {
                    ResetToPending(row, now);
                    pendingRows.Add(row);
                }
                else
                {
                    keptUnchanged++;
                }
            }
            else
            {
                if (row is not null)
                {
                    _dbContext.VoiceoverSegments.Remove(row);
                    existingRows.Remove(row);
                }

                var newRow = new VoiceoverSegment
                {
                    Id = Guid.NewGuid(),
                    TaskItemId = taskItemId,
                    ScriptDraftId = scriptDraft.Id,
                    SceneNumber = segment.SceneNumber,
                    OrderIndex = segment.OrderIndex,
                    Text = TruncateForColumn(segment.Text, 8000),
                    VoiceName = _ttsOptions.Voice,
                    Status = VoiceoverSegment.StatusPending,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                };

                _dbContext.VoiceoverSegments.Add(newRow);
                existingRows.Add(newRow);
                pendingRows.Add(newRow);
            }
        }

        // Rows beyond the current segment count belong to an older, longer script.
        var staleRows = existingRows.Where(row => row.OrderIndex >= segments.Count).ToList();
        _dbContext.VoiceoverSegments.RemoveRange(staleRows);

        await _dbContext.SaveChangesAsync(CancellationToken.None);

        _logger.LogInformation(
            "GenerateVoiceover upserted segments for task {TaskItemId}: total={Total}, unchanged={Unchanged}, pending={Pending}, removedStale={Stale}",
            taskItemId, segments.Count, keptUnchanged, pendingRows.Count, staleRows.Count);

        // 5. Synthesize every pending segment in order; persist per segment.
        var audioDirectory = _fileStorageService.EnsureDirectory(_fileStorageService.GetTaskAudioDirectory(taskItemId));
        var synthesizedCount = 0;
        var failedCount = 0;
        var skippedCount = keptUnchanged;
        double totalDurationSeconds = existingRows
            .Where(row => row.Status == VoiceoverSegment.StatusSynthesized && row.DurationSeconds.HasValue)
            .Sum(row => row.DurationSeconds!.Value);

        foreach (var row in pendingRows.OrderBy(row => row.OrderIndex))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var outputFilePath = Path.Combine(
                audioDirectory,
                $"{row.OrderIndex:D3}_{BuildSlug(row.Text)}.mp3");

            var request = new TtsRequest(taskItemId, row.Text, _ttsOptions.Voice, outputFilePath);

            TtsResult result;
            try
            {
                result = await provider.SynthesizeAsync(request, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                result = new TtsResult(false, null, null, null, $"{ex.GetType().Name}: {ex.Message}");
            }

            var promptLog = new LlmPromptLog
            {
                Id = Guid.NewGuid(),
                TaskItemId = taskItemId,
                ProviderName = provider.ProviderName,
                OperationName = OperationName,
                PromptText = row.Text,
                ResponseText = result.IsSuccess ? result.AudioFilePath : null,
                ModelName = result.ModelName,
                IsSuccess = result.IsSuccess,
                ErrorMessage = result.ErrorMessage,
                CreatedAtUtc = DateTime.UtcNow
            };
            await _llmPromptLogWriter.WriteAsync(promptLog, CancellationToken.None);

            if (result.IsSuccess && !string.IsNullOrEmpty(result.AudioFilePath))
            {
                var durationSeconds = result.DurationSeconds ?? Mp3DurationReader.GetDurationSeconds(result.AudioFilePath, _logger);

                row.Status = VoiceoverSegment.StatusSynthesized;
                row.AudioFilePath = result.AudioFilePath;
                row.DurationSeconds = durationSeconds;
                row.TtsProviderName = provider.ProviderName;
                row.ModelName = result.ModelName;
                row.VoiceName = _ttsOptions.Voice;
                row.ErrorMessage = null;
                row.UpdatedAtUtc = DateTime.UtcNow;

                synthesizedCount++;
                totalDurationSeconds += durationSeconds ?? 0;

                _logger.LogInformation(
                    "Voiceover segment {OrderIndex} synthesized for task {TaskItemId} via {Provider} ({DurationSeconds:F2}s)",
                    row.OrderIndex, taskItemId, provider.ProviderName, durationSeconds ?? 0);
            }
            else
            {
                row.Status = VoiceoverSegment.StatusFailed;
                row.ErrorMessage = TruncateForColumn(string.IsNullOrWhiteSpace(result.ErrorMessage) ? "TTS synthesis returned no audio." : result.ErrorMessage, 4000);
                row.UpdatedAtUtc = DateTime.UtcNow;
                failedCount++;

                _logger.LogWarning(
                    "Voiceover segment {OrderIndex} failed for task {TaskItemId}: {Error}",
                    row.OrderIndex, taskItemId, row.ErrorMessage);
            }

            // Per-segment persistence: a crash never loses finished work.
            await _dbContext.SaveChangesAsync(CancellationToken.None);
        }

        // 6. Write the voiceover.json artifact.
        await WriteArtifactAsync(taskItemId, provider.ProviderName, _ttsOptions.Voice, totalDurationSeconds, existingRows, cancellationToken);

        _logger.LogInformation(
            "GenerateVoiceover finished for task {TaskItemId}: synthesized={Synthesized}, skipped={Skipped}, failed={Failed}, totalDuration={TotalDuration:F2}s",
            taskItemId, synthesizedCount, skippedCount, failedCount, totalDurationSeconds);

        // 7. Summary. Per-segment failures do not abort the job; re-running it retries only them.
        return new VoiceoverGenerationResult(true, null, synthesizedCount, skippedCount, failedCount, totalDurationSeconds);
    }

    /// <inheritdoc />
    public async Task<bool> ResetSegmentAsync(Guid taskItemId, Guid segmentId, CancellationToken cancellationToken = default)
    {
        var segment = await _dbContext.VoiceoverSegments
            .FirstOrDefaultAsync(row => row.Id == segmentId && row.TaskItemId == taskItemId, cancellationToken);

        if (segment is null)
        {
            _logger.LogWarning(
                "ResetSegment: segment {SegmentId} not found for task {TaskItemId}",
                segmentId, taskItemId);
            return false;
        }

        // Remove the old audio file so no orphan mp3 stays on disk.
        if (!string.IsNullOrWhiteSpace(segment.AudioFilePath) && File.Exists(segment.AudioFilePath))
        {
            try
            {
                File.Delete(segment.AudioFilePath);
            }
            catch (IOException exception)
            {
                _logger.LogWarning(exception,
                    "ResetSegment: could not delete old audio file '{AudioFilePath}' for segment {SegmentId}",
                    segment.AudioFilePath, segment.Id);
            }
        }

        ResetToPending(segment, DateTime.UtcNow);
        await _dbContext.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "ResetSegment: segment {OrderIndex} ({SegmentId}) of task {TaskItemId} reset to Pending",
            segment.OrderIndex, segment.Id, taskItemId);
        return true;
    }

    private static void ResetToPending(VoiceoverSegment row, DateTime now)
    {
        row.Status = VoiceoverSegment.StatusPending;
        row.AudioFilePath = null;
        row.DurationSeconds = null;
        row.TtsProviderName = null;
        row.ModelName = null;
        row.ErrorMessage = null;
        row.UpdatedAtUtc = now;
    }

    private async Task WriteArtifactAsync(
        Guid taskItemId,
        string providerName,
        string voiceName,
        double totalDurationSeconds,
        IReadOnlyList<VoiceoverSegment> rows,
        CancellationToken cancellationToken)
    {
        var orderedRows = rows.OrderBy(row => row.OrderIndex).ToList();
        var artifact = new VoiceoverArtifact
        {
            TaskId = taskItemId,
            GeneratedAtUtc = DateTime.UtcNow,
            Provider = providerName,
            Voice = voiceName,
            TotalDurationSeconds = Math.Round(totalDurationSeconds, 3),
            Segments = orderedRows.Select(row => new VoiceoverArtifactSegment
            {
                OrderIndex = row.OrderIndex,
                SceneNumber = row.SceneNumber,
                Text = row.Text,
                AudioFilePath = row.Status == VoiceoverSegment.StatusSynthesized ? row.AudioFilePath : null,
                DurationSeconds = row.DurationSeconds
            }).ToList()
        };

        var json = JsonSerializer.Serialize(artifact, ArtifactJsonOptions);
        var path = _fileStorageService.SaveTaskArtifact(taskItemId, "voiceover.json", json);

        _logger.LogInformation("Voiceover artifact written for task {TaskItemId}: {ArtifactPath}", taskItemId, path);
        await Task.CompletedTask;
    }

    private static string BuildSlug(string text)
    {
        var slug = Regex.Replace(text.Trim().ToLowerInvariant(), @"[^a-z0-9]+", "-").Trim('-');
        if (slug.Length == 0)
        {
            return "seg";
        }

        return slug.Length <= 8 ? slug : slug[..8];
    }

    private static string TruncateForColumn(string value, int maxLength)
    {
        return value.Length <= maxLength ? value : value[..maxLength];
    }

    private sealed class VoiceoverArtifact
    {
        public Guid TaskId { get; set; }

        public DateTime GeneratedAtUtc { get; set; }

        public string Provider { get; set; } = string.Empty;

        public string Voice { get; set; } = string.Empty;

        public double TotalDurationSeconds { get; set; }

        public List<VoiceoverArtifactSegment> Segments { get; set; } = [];
    }

    private sealed class VoiceoverArtifactSegment
    {
        public int OrderIndex { get; set; }

        public int SceneNumber { get; set; }

        public string Text { get; set; } = string.Empty;

        public string? AudioFilePath { get; set; }

        public double? DurationSeconds { get; set; }
    }
}
