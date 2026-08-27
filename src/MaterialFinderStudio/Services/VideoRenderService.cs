using System.Text.Json;
using MaterialFinderStudio.Data;
using MaterialFinderStudio.Models.Dtos;
using MaterialFinderStudio.Models.Entities;
using MaterialFinderStudio.Providers.Storage;
using MaterialFinderStudio.Providers.Video;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace MaterialFinderStudio.Services;

/// <summary>Outcome of one render attempt. Never thrown — always returned.</summary>
public sealed record VideoRenderResult(
    bool Success,
    Guid VideoRenderId,
    string? OutputFilePath,
    long? FileSizeBytes,
    double? TotalDurationSeconds,
    string? ErrorMessage);

public interface IVideoRenderService
{
    /// <summary>
    /// Plans the ffmpeg command from the latest Valid scenario, executes ffmpeg
    /// as a real process and persists a <see cref="VideoRender"/> row with
    /// status/args/error. Never throws; every outcome is persisted.
    /// </summary>
    Task<VideoRenderResult> RenderAsync(Guid taskItemId, CancellationToken cancellationToken = default);
}

public sealed class VideoRenderService : IVideoRenderService
{
    private static readonly JsonSerializerOptions PayloadJsonOptions = new(JsonSerializerDefaults.Web);

    private const int MaxErrorMessageLength = 8000;

    private readonly AppDbContext _dbContext;
    private readonly IScenarioMaterializer _scenarioMaterializer;
    private readonly IFfmpegRunner _ffmpegRunner;
    private readonly IFileStorageService _fileStorageService;
    private readonly IAttributionBuilder _attributionBuilder;
    private readonly ILogger<VideoRenderService> _logger;

    public VideoRenderService(
        AppDbContext dbContext,
        IScenarioMaterializer scenarioMaterializer,
        IFfmpegRunner ffmpegRunner,
        IFileStorageService fileStorageService,
        IAttributionBuilder attributionBuilder,
        ILogger<VideoRenderService> logger)
    {
        _dbContext = dbContext;
        _scenarioMaterializer = scenarioMaterializer;
        _ffmpegRunner = ffmpegRunner;
        _fileStorageService = fileStorageService;
        _attributionBuilder = attributionBuilder;
        _logger = logger;
    }

    public async Task<VideoRenderResult> RenderAsync(Guid taskItemId, CancellationToken cancellationToken = default)
    {
        var taskItem = await _dbContext.TaskItems
            .AsNoTracking()
            .Where(item => item.Id == taskItemId)
            .Select(item => new { item.Id, item.Name })
            .FirstOrDefaultAsync(cancellationToken);

        if (taskItem is null)
        {
            return await PersistFailureRowAsync(
                null, taskItemId, "Task not found.", [], null, null, cancellationToken);
        }

        var scenario = await _dbContext.VideoScenarios
            .AsNoTracking()
            .Where(item => item.TaskItemId == taskItemId && item.Status == VideoScenario.StatusValid)
            .OrderByDescending(item => item.CreatedAtUtc)
            .Select(item => new { item.Id, item.JsonPayload })
            .FirstOrDefaultAsync(cancellationToken);

        // The video directory must exist before planning so the output path is valid.
        var videoDirectory = Path.Combine(_fileStorageService.GetTaskRootPath(taskItemId), "video");
        Directory.CreateDirectory(videoDirectory);

        var outputFilePath = Path.Combine(videoDirectory, $"{BuildSlug(taskItem.Name)}.mp4");

        var planResult = await _scenarioMaterializer.BuildPlanAsync(taskItemId, outputFilePath, cancellationToken);
        if (!planResult.Success || planResult.Plan is null)
        {
            return await PersistFailureRowAsync(
                scenario?.Id, taskItemId, planResult.Error ?? "Scenario materialization failed.",
                [], null, outputFilePath, cancellationToken);
        }

        var plan = planResult.Plan;

        // Insert the Running row immediately so the UI/job system sees progress.
        var renderRow = new VideoRender
        {
            Id = Guid.NewGuid(),
            TaskItemId = taskItemId,
            ScenarioId = scenario?.Id,
            Status = VideoRender.StatusRunning,
            FfmpegArgumentsJson = JsonSerializer.Serialize(plan.Arguments, PayloadJsonOptions),
            OutputFilePath = plan.OutputFilePath,
            TotalDurationSeconds = plan.TotalDurationSeconds,
            CreatedAtUtc = DateTime.UtcNow,
            StartedAtUtc = DateTime.UtcNow
        };

        _dbContext.VideoRenders.Add(renderRow);
        await _dbContext.SaveChangesAsync(cancellationToken);

        if (!_ffmpegRunner.IsAvailable())
        {
            const string error = "ffmpeg not found (set Render:FfmpegPath).";
            _logger.LogError("Render {RenderId} for task {TaskItemId} failed: {Error}", renderRow.Id, taskItemId, error);
            return await FinalizeFailureAsync(renderRow, error, cancellationToken);
        }

        _logger.LogInformation(
            "Render {RenderId} started for task {TaskItemId}: {ArgumentCount} arguments, planned duration {TotalDuration:F2}s",
            renderRow.Id, taskItemId, plan.Arguments.Count, plan.TotalDurationSeconds);

        FfmpegRunResult runResult;
        try
        {
            runResult = await _ffmpegRunner.RunAsync(
                plan.Arguments,
                line => _logger.LogInformation("ffmpeg: {ProgressLine}", line),
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // App shutdown mid-render: mark the row failed (the fetch job itself
            // is reset to Pending by the runner) but rethrow nothing here.
            _logger.LogWarning("Render {RenderId} cancelled by app shutdown", renderRow.Id);
            return await FinalizeFailureAsync(renderRow, "Render cancelled by application shutdown.", cancellationToken);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Render {RenderId} threw unexpectedly", renderRow.Id);
            return await FinalizeFailureAsync(renderRow, $"{exception.GetType().Name}: {exception.Message}", cancellationToken);
        }

        if (!runResult.IsSuccess)
        {
            return await FinalizeFailureAsync(renderRow, runResult.StdErrorTail, cancellationToken);
        }

        var outputInfo = new FileInfo(plan.OutputFilePath);
        if (!outputInfo.Exists || outputInfo.Length == 0)
        {
            return await FinalizeFailureAsync(
                renderRow,
                $"ffmpeg reported success but the output file is missing or empty: {plan.OutputFilePath}",
                cancellationToken);
        }

        var finishedAt = DateTime.UtcNow;
        renderRow.Status = VideoRender.StatusSucceeded;
        renderRow.FileSizeBytes = outputInfo.Length;
        renderRow.FinishedAtUtc = finishedAt;
        await _dbContext.SaveChangesAsync(cancellationToken);

        await WriteSummaryArtifactAsync(taskItemId, renderRow, plan.ToCommandLine(), null, cancellationToken);
        await WriteAttributionArtifactAsync(taskItemId, renderRow, scenario?.JsonPayload, cancellationToken);

        _logger.LogInformation(
            "Render {RenderId} succeeded for task {TaskItemId}: {FileSizeBytes} bytes at {OutputFilePath}",
            renderRow.Id, taskItemId, outputInfo.Length, plan.OutputFilePath);

        return new VideoRenderResult(true, renderRow.Id, plan.OutputFilePath, outputInfo.Length, plan.TotalDurationSeconds, null);
    }

    private async Task<VideoRenderResult> PersistFailureRowAsync(
        Guid? scenarioId,
        Guid taskItemId,
        string errorMessage,
        IReadOnlyList<string> arguments,
        double? totalDurationSeconds,
        string? outputFilePath,
        CancellationToken cancellationToken)
    {
        var renderRow = new VideoRender
        {
            Id = Guid.NewGuid(),
            TaskItemId = taskItemId,
            ScenarioId = scenarioId,
            Status = VideoRender.StatusFailed,
            FfmpegArgumentsJson = JsonSerializer.Serialize(arguments, PayloadJsonOptions),
            OutputFilePath = outputFilePath,
            TotalDurationSeconds = totalDurationSeconds,
            ErrorMessage = TruncateError(errorMessage),
            CreatedAtUtc = DateTime.UtcNow,
            FinishedAtUtc = DateTime.UtcNow
        };

        _dbContext.VideoRenders.Add(renderRow);
        await _dbContext.SaveChangesAsync(cancellationToken);

        await WriteSummaryArtifactAsync(taskItemId, renderRow, null, errorMessage, CancellationToken.None);
        return new VideoRenderResult(false, renderRow.Id, outputFilePath, null, totalDurationSeconds, renderRow.ErrorMessage);
    }

    private async Task<VideoRenderResult> FinalizeFailureAsync(VideoRender renderRow, string errorMessage, CancellationToken cancellationToken)
    {
        renderRow.Status = VideoRender.StatusFailed;
        renderRow.ErrorMessage = TruncateError(errorMessage);
        renderRow.FinishedAtUtc = DateTime.UtcNow;
        await _dbContext.SaveChangesAsync(CancellationToken.None);

        await WriteSummaryArtifactAsync(renderRow.TaskItemId, renderRow, null, errorMessage, CancellationToken.None);
        _logger.LogError("Render {RenderId} for task {TaskItemId} failed", renderRow.Id, renderRow.TaskItemId);

        return new VideoRenderResult(false, renderRow.Id, renderRow.OutputFilePath, null, renderRow.TotalDurationSeconds, renderRow.ErrorMessage);
    }

    private async Task WriteSummaryArtifactAsync(
        Guid taskItemId,
        VideoRender renderRow,
        string? commandLine,
        string? errorMessage,
        CancellationToken cancellationToken)
    {
        try
        {
            var summary = new RenderSummaryArtifact
            {
                VideoRenderId = renderRow.Id,
                TaskItemId = taskItemId,
                ScenarioId = renderRow.ScenarioId,
                Status = renderRow.Status,
                CommandLine = commandLine,
                OutputFilePath = renderRow.OutputFilePath,
                FileSizeBytes = renderRow.FileSizeBytes,
                TotalDurationSeconds = renderRow.TotalDurationSeconds,
                ErrorMessage = errorMessage,
                StartedAtUtc = renderRow.StartedAtUtc,
                FinishedAtUtc = renderRow.FinishedAtUtc
            };

            _fileStorageService.SaveTaskArtifact(
                taskItemId,
                "render.json",
                JsonSerializer.Serialize(summary, new JsonSerializerOptions(PayloadJsonOptions) { WriteIndented = true }));
            await Task.CompletedTask;
        }
        catch (Exception exception)
        {
            // The artifact is a convenience copy; the DB row is authoritative.
            _logger.LogWarning(exception, "Failed to write render.json artifact for task {TaskItemId}", taskItemId);
        }
    }

    /// <summary>
    /// License-compliance artifact (project rule): every Succeeded render gets
    /// artifacts/attribution-{renderId}.txt listing one block per used asset.
    /// Assets with incomplete metadata are flagged inline, never dropped. A
    /// failure to write the file is logged but does not fail the render — the
    /// same list is rebuilt for the UI from the database on demand.
    /// </summary>
    private async Task WriteAttributionArtifactAsync(
        Guid taskItemId,
        VideoRender renderRow,
        string? scenarioJsonPayload,
        CancellationToken cancellationToken)
    {
        try
        {
            var usedAssets = await LoadUsedAssetsAsync(scenarioJsonPayload, cancellationToken);
            if (usedAssets.Count == 0)
            {
                _logger.LogWarning(
                    "Render {RenderId} succeeded but no material assets could be resolved for its scenario; no attribution artifact written",
                    renderRow.Id);
                return;
            }

            var result = _attributionBuilder.Build(usedAssets.Select(asset => (asset.Id, new AttributionAsset(
                asset.Title,
                asset.AuthorName,
                asset.LicenseType,
                asset.SourceName,
                asset.SourceUrl,
                asset.ProviderName,
                asset.AttributionText))));

            var builder = new System.Text.StringBuilder();
            builder.AppendLine($"Attribution for render {renderRow.Id}");
            builder.AppendLine($"Task: {taskItemId}");
            builder.AppendLine($"Generated: {DateTime.UtcNow:u}");
            if (result.Warnings.Count > 0)
            {
                builder.AppendLine($"WARNING: {result.Warnings.Count} asset(s) have incomplete license metadata:");
                foreach (var warning in result.Warnings)
                {
                    builder.AppendLine($"  - \"{warning.Title}\" ({warning.AssetId}) missing: {string.Join(", ", warning.MissingFields)}");
                }
            }

            builder.AppendLine();
            builder.Append(result.Text);

            _fileStorageService.SaveTaskArtifact(taskItemId, $"attribution-{renderRow.Id}.txt", builder.ToString());

            if (result.Warnings.Count > 0)
            {
                _logger.LogWarning(
                    "Attribution artifact for render {RenderId} flags {WarningCount} asset(s) with incomplete license metadata",
                    renderRow.Id, result.Warnings.Count);
            }
            else
            {
                _logger.LogInformation("Attribution artifact written for render {RenderId}", renderRow.Id);
            }
        }
        catch (Exception exception)
        {
            // The DB rows remain authoritative; the UI rebuilds the list on demand.
            _logger.LogWarning(exception, "Failed to write attribution artifact for render {RenderId}", renderRow.Id);
        }

        await Task.CompletedTask;
    }

    /// <summary>Assets referenced by the scenario payload, in scene order.</summary>
    private async Task<List<MaterialAsset>> LoadUsedAssetsAsync(string? scenarioJsonPayload, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(scenarioJsonPayload))
        {
            return [];
        }

        VideoScenarioDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<VideoScenarioDto>(scenarioJsonPayload, PayloadJsonOptions);
        }
        catch (JsonException exception)
        {
            _logger.LogWarning("Scenario payload is not parseable while building attribution: {Message}", exception.Message);
            return [];
        }

        if (dto?.Scenes is not { Count: > 0 })
        {
            return [];
        }

        var assetIds = dto.Scenes.OrderBy(scene => scene.SceneNumber).Select(scene => scene.MaterialAssetId).Distinct().ToList();
        var assets = await _dbContext.MaterialAssets
            .AsNoTracking()
            .Where(asset => assetIds.Contains(asset.Id))
            .ToListAsync(cancellationToken);

        return assetIds
            .Select(assetId => assets.FirstOrDefault(asset => asset.Id == assetId))
            .Where(asset => asset is not null)
            .Cast<MaterialAsset>()
            .ToList();
    }

    private static string TruncateError(string error)
        => error.Length <= MaxErrorMessageLength ? error : error[..MaxErrorMessageLength];

    /// <summary>File-system safe slug from the task name; falls back to "task".</summary>
    private static string BuildSlug(string name)
    {
        var builder = new System.Text.StringBuilder();
        var lastWasDash = false;

        foreach (var character in name.Trim().ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(character))
            {
                builder.Append(character);
                lastWasDash = false;
            }
            else if (!lastWasDash && builder.Length > 0)
            {
                builder.Append('-');
                lastWasDash = true;
            }

            if (builder.Length >= 60)
            {
                break;
            }
        }

        var slug = builder.ToString().Trim('-');
        return slug.Length == 0 ? "task" : slug;
    }

    private sealed class RenderSummaryArtifact
    {
        public Guid VideoRenderId { get; set; }
        public Guid TaskItemId { get; set; }
        public Guid? ScenarioId { get; set; }
        public string Status { get; set; } = string.Empty;
        public string? CommandLine { get; set; }
        public string? OutputFilePath { get; set; }
        public long? FileSizeBytes { get; set; }
        public double? TotalDurationSeconds { get; set; }
        public string? ErrorMessage { get; set; }
        public DateTime? StartedAtUtc { get; set; }
        public DateTime? FinishedAtUtc { get; set; }
    }
}
