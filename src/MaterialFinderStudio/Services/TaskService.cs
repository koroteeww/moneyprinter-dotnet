using System.Security.Cryptography;
using System.Text.Json;
using MaterialFinderStudio.Configuration;
using MaterialFinderStudio.Data;
using MaterialFinderStudio.Models.Dtos;
using MaterialFinderStudio.Providers.Materials;
using MaterialFinderStudio.Providers.Llm;
using MaterialFinderStudio.Providers.Video;
using MaterialFinderStudio.Providers.Storage;
using MaterialFinderStudio.Models.Entities;
using MaterialFinderStudio.Models.Enums;
using MaterialFinderStudio.ViewModels.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TaskStatus = MaterialFinderStudio.Models.Enums.TaskStatus;

namespace MaterialFinderStudio.Services;

public class TaskService : ITaskService
{
    // One-time cutoff for legacy orphan rows created before Slice A2 removed the duplicate save path.
    // Rows without a LocalPath created before this date point at files that were never downloaded.
    private static readonly DateTime OrphanAssetCutoffUtc = new(2026, 8, 23, 0, 0, 0, DateTimeKind.Utc);

    private readonly AppDbContext _dbContext;
    private readonly IFileStorageService _fileStorageService;
    private readonly ILlmPromptLogWriter _llmPromptLogWriter;
    private readonly ISearchTermGenerationService _searchTermGenerationService;
    private readonly IProviderRegistry _providerRegistry;
    private readonly IMaterialSearchOrchestrator _materialSearchOrchestrator;
    private readonly IFfmpegRunner _ffmpegRunner;
    private readonly IAttributionBuilder _attributionBuilder;
    private readonly ScenarioOptions _scenarioOptions;
    private readonly ILogger<TaskService> _logger;

    public TaskService(
        AppDbContext dbContext,
        IFileStorageService fileStorageService,
        ILlmPromptLogWriter llmPromptLogWriter,
        ISearchTermGenerationService searchTermGenerationService,
        IProviderRegistry providerRegistry,
        IMaterialSearchOrchestrator materialSearchOrchestrator,
        IFfmpegRunner ffmpegRunner,
        IAttributionBuilder attributionBuilder,
        Microsoft.Extensions.Options.IOptions<ScenarioOptions> scenarioOptions,
        ILogger<TaskService> logger)
    {
        _dbContext = dbContext;
        _fileStorageService = fileStorageService;
        _llmPromptLogWriter = llmPromptLogWriter;
        _searchTermGenerationService = searchTermGenerationService;
        _providerRegistry = providerRegistry;
        _materialSearchOrchestrator = materialSearchOrchestrator;
        _ffmpegRunner = ffmpegRunner;
        _attributionBuilder = attributionBuilder;
        _scenarioOptions = scenarioOptions.Value;
        _logger = logger;
    }

    public async Task<IReadOnlyList<TaskListItemVm>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        return await _dbContext.TaskItems
            .AsNoTracking()
            .OrderByDescending(task => task.CreatedAtUtc)
            .Select(task => new TaskListItemVm
            {
                Id = task.Id,
                Topic = task.Name,
                Status = task.Status.ToString(),
                CreatedAtUtc = task.CreatedAtUtc,
                UpdatedAtUtc = task.UpdatedAtUtc
            })
            .ToListAsync(cancellationToken);
    }

    public async Task<TaskDetailsVm?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var diagnostics = await _dbContext.ProviderSearchRuns
            .AsNoTracking()
            .Where(run => run.TaskItemId == id)
            .OrderByDescending(run => run.CreatedAtUtc)
            .Select(run => new TaskDiagnosticEntryVm
            {
                Category = "provider-search",
                Message = $"{run.ProviderName} / {run.QueryText} / {run.Status}" + (string.IsNullOrWhiteSpace(run.ErrorMessage) ? string.Empty : $" - {run.ErrorMessage}"),
                Level = run.Status == ProviderSearchStatus.Failed ? "Warning" : "Information",
                OccurredAtUtc = run.CompletedAtUtc ?? run.StartedAtUtc ?? run.CreatedAtUtc
            })
            .ToListAsync(cancellationToken);

        var llmDiagnostics = await _dbContext.LlmPromptLogs
            .AsNoTracking()
            .Where(log => log.TaskItemId == id)
            .OrderByDescending(log => log.CreatedAtUtc)
            .Select(log => new TaskDiagnosticEntryVm
            {
                Category = "llm",
                Message = $"{log.OperationName} / {log.ProviderName} / success={log.IsSuccess}" + (string.IsNullOrWhiteSpace(log.ErrorMessage) ? string.Empty : $" - {log.ErrorMessage}"),
                Level = log.IsSuccess ? "Information" : "Warning",
                OccurredAtUtc = log.CreatedAtUtc
            })
            .ToListAsync(cancellationToken);

        var task = await _dbContext.TaskItems
            .AsNoTracking()
            .Include(t => t.SearchQueries)
            .Where(task => task.Id == id)
            .Select(task => new TaskDetailsVm
            {
                Id = task.Id,
                Topic = task.Name,
                Status = task.Status.ToString(),
                Notes = task.Description,
                CreatedAtUtc = task.CreatedAtUtc,
                UpdatedAtUtc = task.UpdatedAtUtc,
                CompletedAtUtc = task.CompletedAtUtc
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (task is null)
        {
            return null;
        }

        task.SearchQueries = await _dbContext.SearchQueries
            .AsNoTracking()
            .Where(query => query.TaskItemId == id)
            .OrderBy(query => query.SortOrder)
            .Select(query => new SearchQueryEditVm
            {
                QueryId = query.Id,
                QueryType = query.QueryType.ToString(),
                Text = query.Text,
                SortOrder = query.SortOrder
            })
            .ToListAsync(cancellationToken);

        task.FetchJobs = await _dbContext.FetchJobs
            .AsNoTracking()
            .Where(job => job.TaskItemId == id)
            .OrderByDescending(job => job.CreatedAtUtc)
            .Select(job => new FetchJobVm
            {
                Id = job.Id,
                Kind = job.Kind,
                Status = job.Status,
                Attempts = job.Attempts,
                MaxAttempts = job.MaxAttempts,
                LastError = job.LastError,
                CreatedAtUtc = job.CreatedAtUtc,
                FinishedAtUtc = job.FinishedAtUtc
            })
            .ToListAsync(cancellationToken);

        task.ScriptDrafts = await _dbContext.ScriptDrafts
            .AsNoTracking()
            .Where(script => script.TaskItemId == id)
            .OrderByDescending(script => script.Version)
            .Select(script => new ScriptDraftVm
            {
                Id = script.Id,
                Version = script.Version,
                Title = script.Title,
                Content = script.Content,
                SourceSummary = script.SourceSummary,
                CreatedAtUtc = script.CreatedAtUtc,
                UpdatedAtUtc = script.UpdatedAtUtc
            })
            .ToListAsync(cancellationToken);

        var materialAssets = await _dbContext.MaterialAssets
            .AsNoTracking()
            .Where(asset => asset.TaskItemId == id)
            .OrderByDescending(asset => asset.CreatedAtUtc)
                .Select(asset => new MaterialAssetVm
                {
                    Id = asset.Id,
                    ProviderName = asset.ProviderName,
                    SourceName = asset.SourceName,
                    AssetId = asset.AssetId,
                    Title = asset.Title,
                    SourceUrl = asset.SourceUrl,
                    AuthorName = asset.AuthorName,
                    LicenseType = asset.LicenseType,
                    AttributionText = asset.AttributionText,
                    LocalPath = asset.LocalPath,
                    Description = asset.Description,
                    Width = asset.Width,
                    Height = asset.Height,
                    ReviewStatus = asset.ReviewStatus.ToString(),
                    ReviewStatusLabel = asset.ReviewStatus.ToString(),
                    CreatedAtUtc = asset.CreatedAtUtc
                })
            .ToListAsync(cancellationToken);

        task.MaterialAssets = materialAssets;

        task.VoiceoverSegments = await _dbContext.VoiceoverSegments
            .AsNoTracking()
            .Where(segment => segment.TaskItemId == id)
            .OrderBy(segment => segment.OrderIndex)
            .Select(segment => new VoiceoverSegmentVm
            {
                Id = segment.Id,
                OrderIndex = segment.OrderIndex,
                SceneNumber = segment.SceneNumber,
                TextPreview = segment.Text.Length <= 160 ? segment.Text : segment.Text.Substring(0, 160) + "…",
                Status = segment.Status,
                DurationSeconds = segment.DurationSeconds,
                AudioFilePath = segment.AudioFilePath,
                ErrorMessage = segment.ErrorMessage,
                TtsProviderName = segment.TtsProviderName,
                ModelName = segment.ModelName,
                VoiceName = segment.VoiceName
            })
            .ToListAsync(cancellationToken);

        var renders = await _dbContext.VideoRenders
            .AsNoTracking()
            .Where(render => render.TaskItemId == id)
            .OrderByDescending(render => render.CreatedAtUtc)
            .Select(render => new VideoRenderVm
            {
                Id = render.Id,
                Status = render.Status,
                OutputFilePath = render.OutputFilePath,
                FileSizeBytes = render.FileSizeBytes,
                TotalDurationSeconds = render.TotalDurationSeconds,
                ErrorMessage = render.ErrorMessage,
                CreatedAtUtc = render.CreatedAtUtc,
                FinishedAtUtc = render.FinishedAtUtc
            })
            .ToListAsync(cancellationToken);

        // File name is derived on the client side of the query (Path.GetFileName
        // cannot be translated to SQL).
        foreach (var render in renders)
        {
            render.FileName = string.IsNullOrWhiteSpace(render.OutputFilePath)
                ? null
                : Path.GetFileName(render.OutputFilePath);
        }

        task.VideoRenders = renders;

        task.IsFfmpegAvailable = _ffmpegRunner.IsAvailable();
        task.FfmpegVersion = _ffmpegRunner.VersionString;

        task.Scenario = await BuildScenarioVmAsync(id, cancellationToken);

        task.LatestRenderAttribution = await BuildLatestRenderAttributionAsync(id, cancellationToken);

        task.ProviderMaterialCounts = await GetProviderMaterialCountsAsync(id, cancellationToken);
        task.Providers = _providerRegistry.GetAll().Select(provider => new ProviderSelectionVm
        {
            Name = provider.Name,
            SourceName = provider.SourceName,
            IsSelected = true
        }).ToList();
        task.Diagnostics = diagnostics
            .Concat(llmDiagnostics)
            .OrderByDescending(entry => entry.OccurredAtUtc)
            .ToList();

        return task;
    }

    /// <summary>
    /// Loads the latest video scenario of the task and joins its scenes with the
    /// voiceover segment texts and material metadata for the details view.
    /// </summary>
    private async Task<ScenarioVm?> BuildScenarioVmAsync(Guid id, CancellationToken cancellationToken)
    {
        var scenarioRow = await _dbContext.VideoScenarios
            .AsNoTracking()
            .Where(scenario => scenario.TaskItemId == id)
            .OrderByDescending(scenario => scenario.CreatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);

        if (scenarioRow is null)
        {
            return null;
        }

        var scenarioVm = new ScenarioVm
        {
            Id = scenarioRow.Id,
            Status = scenarioRow.Status,
            ValidationErrors = scenarioRow.ValidationErrors,
            ModelName = scenarioRow.ModelName,
            CreatedAtUtc = scenarioRow.CreatedAtUtc
        };

        VideoScenarioDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<VideoScenarioDto>(scenarioRow.JsonPayload,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch (JsonException)
        {
            dto = null;
        }

        if (dto is null || dto.Scenes.Count == 0)
        {
            // Invalid rows may carry raw LLM output that never parsed; show them without a scene table.
            return scenarioVm;
        }

        var segments = await _dbContext.VoiceoverSegments
            .AsNoTracking()
            .Where(segment => segment.TaskItemId == id)
            .ToDictionaryAsync(segment => segment.OrderIndex, cancellationToken);

        var assets = await _dbContext.MaterialAssets
            .AsNoTracking()
            .Where(asset => asset.TaskItemId == id)
            .ToDictionaryAsync(asset => asset.Id, cancellationToken);

        // Estimated per-scene durations: deterministic slices of each segment's
        // measured audio duration (same math the render pipeline uses).
        var estimatedDurations = new Dictionary<int, double>();
        foreach (var segmentGroup in dto.Scenes.GroupBy(scene => scene.VoiceoverSegmentOrderIndex))
        {
            if (!segments.TryGetValue(segmentGroup.Key, out var segment)
                || segment.DurationSeconds is not { } segmentDuration
                || segmentDuration <= 0)
            {
                continue;
            }

            var orderedScenes = segmentGroup.OrderBy(scene => scene.SceneNumber).ToList();
            var weights = ScenarioSceneTimer.AreTextPartsUsable(
                    segment.Text,
                    orderedScenes.Select(scene => scene.TextPart).ToList())
                ? orderedScenes.Select(scene => (double)scene.TextPart!.Trim().Length).ToList()
                : orderedScenes.Select(_ => 1d).ToList();

            if (ScenarioSceneTimer.TrySlice(
                    segmentDuration,
                    weights,
                    _scenarioOptions.MinSceneDurationSeconds,
                    out var slices,
                    out _))
            {
                for (var i = 0; i < orderedScenes.Count; i++)
                {
                    estimatedDurations[orderedScenes[i].SceneNumber] = slices[i].DurationSeconds;
                }
            }
        }

        scenarioVm.Scenes = dto.Scenes
            .OrderBy(scene => scene.SceneNumber)
            .Select(scene =>
            {
                segments.TryGetValue(scene.VoiceoverSegmentOrderIndex, out var segment);
                assets.TryGetValue(scene.MaterialAssetId, out var asset);

                var textPreview = string.Empty;
                if (segment is not null)
                {
                    textPreview = segment.Text.Length <= 160 ? segment.Text : segment.Text[..160] + "…";
                }

                var textPartPreview = scene.TextPart is { Length: > 0 } textPart
                    ? (textPart.Length <= 120 ? textPart : textPart[..120] + "…")
                    : null;

                var materialFileName = asset?.LocalPath is { Length: > 0 } localPath && File.Exists(localPath)
                    ? Path.GetFileName(localPath)
                    : null;

                return new ScenarioSceneVm
                {
                    SceneNumber = scene.SceneNumber,
                    VoiceoverSegmentOrderIndex = scene.VoiceoverSegmentOrderIndex,
                    MaterialAssetId = scene.MaterialAssetId,
                    Transition = scene.Transition,
                    Note = scene.Note,
                    TextPartPreview = textPartPreview,
                    SegmentTextPreview = textPreview,
                    EstimatedDurationSeconds = estimatedDurations.TryGetValue(scene.SceneNumber, out var duration)
                        ? duration
                        : null,
                    MaterialTitle = asset?.Title,
                    MaterialProviderName = asset?.ProviderName,
                    ReviewStatus = asset?.ReviewStatus.ToString(),
                    MaterialFileName = materialFileName
                };
            })
            .ToList();

        return scenarioVm;
    }

    /// <summary>
    /// Builds the attribution list for the latest Succeeded render: the assets
    /// referenced by that render's scenario. Returns null when no render has
    /// succeeded yet or its scenario references no assets.
    /// </summary>
    private async Task<AttributionVm?> BuildLatestRenderAttributionAsync(Guid id, CancellationToken cancellationToken)
    {
        var latestSucceeded = await _dbContext.VideoRenders
            .AsNoTracking()
            .Where(render => render.TaskItemId == id && render.Status == VideoRender.StatusSucceeded)
            .OrderByDescending(render => render.CreatedAtUtc)
            .Select(render => new { render.Id })
            .FirstOrDefaultAsync(cancellationToken);

        if (latestSucceeded is null)
        {
            return null;
        }

        var assetIds = await LoadScenarioAssetIdsAsync(id, cancellationToken);
        if (assetIds.Count == 0)
        {
            return null;
        }

        var assets = await _dbContext.MaterialAssets
            .AsNoTracking()
            .Where(asset => assetIds.Contains(asset.Id))
            .ToListAsync(cancellationToken);

        // Preserve scenario scene order (assetIds order), not DB order.
        var orderedAssets = assetIds
            .Select(assetId => assets.FirstOrDefault(asset => asset.Id == assetId))
            .Where(asset => asset is not null)
            .Cast<MaterialAsset>()
            .ToList();

        var result = _attributionBuilder.Build(orderedAssets.Select(asset => (asset.Id, new AttributionAsset(
            asset.Title,
            asset.AuthorName,
            asset.LicenseType,
            asset.SourceName,
            asset.SourceUrl,
            asset.ProviderName,
            asset.AttributionText))));

        return new AttributionVm
        {
            VideoRenderId = latestSucceeded.Id,
            Blocks = result.Blocks,
            Warnings = result.Warnings.Select(warning => new AttributionWarningVm
            {
                AssetId = warning.AssetId,
                Title = warning.Title,
                MissingFields = warning.MissingFields
            }).ToList()
        };
    }

    /// <summary>
    /// Distinct material asset ids of the latest Valid scenario of the task,
    /// in scene order. Empty when no Valid scenario exists or it does not parse.
    /// </summary>
    private async Task<List<Guid>> LoadScenarioAssetIdsAsync(Guid id, CancellationToken cancellationToken)
    {
        var payloadJson = await _dbContext.VideoScenarios
            .AsNoTracking()
            .Where(scenario => scenario.TaskItemId == id && scenario.Status == VideoScenario.StatusValid)
            .OrderByDescending(scenario => scenario.CreatedAtUtc)
            .Select(scenario => scenario.JsonPayload)
            .FirstOrDefaultAsync(cancellationToken);

        if (string.IsNullOrWhiteSpace(payloadJson))
        {
            return [];
        }

        try
        {
            var dto = JsonSerializer.Deserialize<VideoScenarioDto>(payloadJson,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

            return dto?.Scenes.Count > 0
                ? dto.Scenes.OrderBy(scene => scene.SceneNumber).Select(scene => scene.MaterialAssetId).Distinct().ToList()
                : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public async Task<Guid> CreateAsync(TaskCreateVm model, CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var taskItem = new TaskItem
        {
            Id = Guid.NewGuid(),
            Name = model.Topic.Trim().Substring(0, Math.Min(model.Topic.Trim().Length, 200)),
            Description = string.IsNullOrWhiteSpace(model.Notes) ? string.Empty : model.Notes.Trim().Substring(0, Math.Min(model.Notes.Trim().Length, 2000)),
            Status = TaskStatus.Draft,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

        _dbContext.TaskItems.Add(taskItem);
        await _dbContext.SaveChangesAsync(cancellationToken);

        _fileStorageService.EnsureTaskFolderStructure(taskItem.Id);

        await _llmPromptLogWriter.WriteAsync(new LlmPromptLog
        {
            Id = Guid.NewGuid(),
            TaskItemId = taskItem.Id,
            ProviderName = "system",
            OperationName = "task.create",
            PromptText = $"Created task '{taskItem.Name}'",
            ResponseText = null,
            ModelName = null,
            IsSuccess = true,
            ErrorMessage = null,
            CreatedAtUtc = now
        }, cancellationToken);

        return taskItem.Id;
    }

    public async Task<bool> GenerateSearchTermsAsync(Guid taskItemId, CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("GenerateSearchTerms started for task {TaskItemId}", taskItemId);
        var result = await _searchTermGenerationService.GenerateAsync(taskItemId, cancellationToken);
        _logger.LogInformation("GenerateSearchTerms finished for task {TaskItemId} with result={Success} queryCount={QueryCount}",
            taskItemId,
            result is not null,
            result?.Queries.Count ?? 0);

        return result is not null;
    }

    public async Task<int> CleanupOrphanMaterialAssetsAsync(Guid taskItemId, CancellationToken cancellationToken = default)
    {
        var removed = await _dbContext.MaterialAssets
            .Where(asset => asset.TaskItemId == taskItemId
                            && (asset.LocalPath == null || asset.LocalPath == string.Empty)
                            && asset.CreatedAtUtc < OrphanAssetCutoffUtc)
            .ExecuteDeleteAsync(cancellationToken);

        if (removed > 0)
        {
            _logger.LogInformation("CleanupOrphanMaterialAssets removed {RemovedCount} orphan material assets for task {TaskItemId}", removed, taskItemId);
        }
        else
        {
            _logger.LogInformation("CleanupOrphanMaterialAssets found no orphan material assets for task {TaskItemId}", taskItemId);
        }

        return removed;
    }

    public async Task<bool> UpsertSearchQueryAsync(Guid taskItemId, SearchQueryEditVm model, CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("UpsertSearchQueryAsync called for task {TaskItemId} with queryId={queryId}", taskItemId, model.QueryId);
        
        var taskExists = await _dbContext.TaskItems.AnyAsync(t => t.Id == taskItemId, cancellationToken);
        if (!taskExists)
        {
            _logger.LogInformation("Task {TaskItemId} does not exist; recovering via query lookup", taskItemId);
            var q = await _dbContext.SearchQueries.FirstOrDefaultAsync(x => x.Id == model.QueryId, cancellationToken);
            taskItemId = q?.TaskItemId ?? Guid.Empty;
            var taskExists2 = await _dbContext.TaskItems.AnyAsync(t => t.Id == taskItemId, cancellationToken);
            if (!taskExists2)
            {    
                _logger.LogInformation("Task {TaskItemId} still does not exist after checking query {QueryId}", taskItemId, model.QueryId);
                return false;
            }
            else
            {
                _logger.LogInformation("Task {TaskItemId} recovered after checking query {QueryId}", taskItemId, model.QueryId);
            }
        }

        var now = DateTime.UtcNow;
        SearchQuery? query = null;

        if (model.QueryId != Guid.Empty)
        {
            query = await _dbContext.SearchQueries.FirstOrDefaultAsync(x => x.Id == model.QueryId && x.TaskItemId == taskItemId, cancellationToken);
            if (query is null)
            {
                return false;
            }
        }

        if (query is null)
        {
            query = new SearchQuery
            {
                Id = Guid.NewGuid(),
                TaskItemId = taskItemId,
                CreatedAtUtc = now
            };
            _dbContext.SearchQueries.Add(query);
        }

        if (!Enum.TryParse<SearchQueryType>(model.QueryType, true, out var queryType))
        {
            queryType = SearchQueryType.Primary;
        }

        query.QueryType = queryType;
        query.Text = model.Text.Trim();
        query.SortOrder = model.SortOrder;
        query.UpdatedAtUtc = now;

        await _dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<bool> DeleteSearchQueryAsync(Guid taskItemId, Guid searchQueryId, CancellationToken cancellationToken = default)
    {
        var query = await _dbContext.SearchQueries.FirstOrDefaultAsync(x => x.Id == searchQueryId && x.TaskItemId == taskItemId, cancellationToken);
        if (query is null)
        {
            return false;
        }

        _dbContext.SearchQueries.Remove(query);
        await _dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<bool> SearchMaterialsAsync(Guid taskItemId, IReadOnlyCollection<string> providerNames, CancellationToken cancellationToken = default)
        => await _materialSearchOrchestrator.SearchAsync(taskItemId, providerNames, cancellationToken);

    public async Task<IReadOnlyList<ProviderMaterialCountVm>> GetProviderMaterialCountsAsync(Guid taskItemId, CancellationToken cancellationToken = default)
    {
        var counts = await _dbContext.MaterialAssets
            .AsNoTracking()
            .Where(asset => asset.TaskItemId == taskItemId)
            .GroupBy(asset => asset.ProviderName)
            .Select(group => new ProviderMaterialCountVm
            {
                ProviderName = group.Key,
                MaterialCount = group.Count()
            })
            .ToListAsync(cancellationToken);

        var allProviders = _providerRegistry.GetAll();
        return allProviders
            .Select(provider => counts.FirstOrDefault(x => x.ProviderName == provider.Name) ?? new ProviderMaterialCountVm
            {
                ProviderName = provider.Name,
                MaterialCount = 0
            })
            .ToList();
    }

    public async Task<bool> UpdateMaterialReviewStatusAsync(Guid taskItemId, Guid materialAssetId, MaterialReviewStatus reviewStatus, CancellationToken cancellationToken = default)
    {
        var asset = await _dbContext.MaterialAssets
            .FirstOrDefaultAsync(a => a.Id == materialAssetId && a.TaskItemId == taskItemId, cancellationToken);

        if (asset is null)
        {
            return false;
        }

        asset.ReviewStatus = reviewStatus;
        asset.ReviewedAtUtc = DateTime.UtcNow;
        await _dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<ContentHashBackfillResult> BackfillContentHashesAsync(Guid taskItemId, CancellationToken cancellationToken = default)
    {
        var assetsWithoutHash = await _dbContext.MaterialAssets
            .Where(a => a.TaskItemId == taskItemId && a.ContentHashSha256 == null)
            .ToListAsync(cancellationToken);

        var hashesComputed = 0;
        var brokenRemoved = 0;

        foreach (var asset in assetsWithoutHash)
        {
            if (string.IsNullOrWhiteSpace(asset.LocalPath) || !File.Exists(asset.LocalPath))
            {
                _logger.LogInformation(
                    "Backfill hashes: removing material asset {AssetId} for task {TaskItemId} because its file is missing at '{LocalPath}'",
                    asset.Id, taskItemId, asset.LocalPath);
                _dbContext.MaterialAssets.Remove(asset);
                brokenRemoved++;
                continue;
            }

            string hash;
            await using (var fs = File.OpenRead(asset.LocalPath))
                hash = Convert.ToHexString(await SHA256.HashDataAsync(fs, cancellationToken)).ToLowerInvariant();

            asset.ContentHashSha256 = hash;
            hashesComputed++;
            _logger.LogInformation(
                "Backfill hashes: computed sha256 {Hash} for material asset {AssetId} of task {TaskItemId}",
                hash, asset.Id, taskItemId);
        }

        await _dbContext.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Backfill hashes finished for task {TaskItemId}: {HashesComputed} hashes computed, {BrokenRowsRemoved} broken rows removed",
            taskItemId, hashesComputed, brokenRemoved);

        return new ContentHashBackfillResult(hashesComputed, brokenRemoved);
    }

}
