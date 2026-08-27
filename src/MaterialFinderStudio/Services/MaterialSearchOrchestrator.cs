using MaterialFinderStudio.Data;
using MaterialFinderStudio.Configuration;
using MaterialFinderStudio.Models.Entities;
using MaterialFinderStudio.Models.Enums;
using MaterialFinderStudio.Providers.Materials;
using MaterialFinderStudio.Providers.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Security.Cryptography;
using System.Text;

namespace MaterialFinderStudio.Services;

public sealed class MaterialSearchOrchestrator : IMaterialSearchOrchestrator
{
    private readonly AppDbContext _dbContext;
    private readonly IProviderRegistry _providerRegistry;
    private readonly IFileStorageService _fileStorageService;
    private readonly MaterialSearchOptions _options;
    private readonly ILogger<MaterialSearchOrchestrator> _logger;

    public MaterialSearchOrchestrator(
        AppDbContext dbContext,
        IProviderRegistry providerRegistry,
        IFileStorageService fileStorageService,
        IOptions<MaterialSearchOptions> options,
        ILogger<MaterialSearchOrchestrator> logger)
    {
        _dbContext = dbContext;
        _providerRegistry = providerRegistry;
        _fileStorageService = fileStorageService;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<bool> SearchAsync(Guid taskItemId, IReadOnlyCollection<string>? providerNames = null, CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Material search started for task {TaskItemId}", taskItemId);
        var task = await _dbContext.TaskItems
            .Include(t => t.SearchQueries)
            .FirstOrDefaultAsync(t => t.Id == taskItemId, cancellationToken);

        if (task is null || task.SearchQueries.Count == 0)
        {
            return false;
        }

        var allowedProviders = ResolveProviders(providerNames);
        if (allowedProviders.Count == 0)
        {
            _logger.LogWarning("Material search stopped for task {TaskItemId}: no providers matched the requested filter", taskItemId);
            return false;
        }

        _logger.LogInformation("Material search for task {TaskItemId} will use providers: {Providers}",
            taskItemId,
            string.Join(", ", allowedProviders.Select(provider => provider.Name)));

        var now = DateTime.UtcNow;
        var queries = task.SearchQueries.OrderBy(q => q.SortOrder).ToList();
        var stats = new SearchStats();

        try
        {
            foreach (var query in queries)
            {
                foreach (var provider in allowedProviders)
                {
                    var existingCount = await _dbContext.MaterialAssets
                        .AsNoTracking()
                        .CountAsync(asset => asset.TaskItemId == task.Id && asset.ProviderName == provider.Name, cancellationToken);

                    if (existingCount >= _options.MaxAssetsPerProviderPerTask)
                    {
                        _logger.LogInformation(
                            "Skipping provider {ProviderName} for task {TaskItemId}: material count {MaterialCount} reached MaxAssetsPerProviderPerTask={Cap}",
                            provider.Name, task.Id, existingCount, _options.MaxAssetsPerProviderPerTask);
                        continue;
                    }

                    stats.ProviderRuns++;
                    await SearchProviderAsync(task, query, provider, now, stats, cancellationToken);
                }
            }
        }
        catch (OperationCanceledException ex)
        {
            // Everything completed so far is already persisted incrementally.
            // Mark runs still stuck in Running as Failed so no invisible work remains.
            _logger.LogWarning(ex, "Material search cancelled for task {TaskItemId}; completed runs and assets remain persisted", taskItemId);
            await MarkRunningRunsFailedAsync(task.Id);
            return false;
        }

        _logger.LogInformation(
            "Material search summary for task {TaskItemId}: providerRuns={ProviderRuns} (queries x providers processed), assetsSaved={AssetsSaved}, duplicatesSkipped={DuplicatesSkipped}, providerFailures={ProviderFailures}",
            taskItemId,
            stats.ProviderRuns,
            stats.AssetsSaved,
            stats.DuplicatesSkipped,
            stats.ProviderFailures);
        return true;
    }

    /// <summary>Mutable counters aggregated across one SearchAsync run.</summary>
    private sealed class SearchStats
    {
        public int ProviderRuns;
        public int AssetsSaved;
        public int DuplicatesSkipped;
        public int ProviderFailures;
    }

    private async Task MarkRunningRunsFailedAsync(Guid taskItemId)
    {
        var runningRuns = await _dbContext.ProviderSearchRuns
            .Where(r => r.TaskItemId == taskItemId && r.Status == ProviderSearchStatus.Running)
            .ToListAsync();

        foreach (var runningRun in runningRuns)
        {
            runningRun.Status = ProviderSearchStatus.Failed;
            runningRun.CompletedAtUtc = DateTime.UtcNow;
            runningRun.ErrorMessage = "Cancelled";
        }

        // Use CancellationToken.None: the request token is already cancelled here.
        await _dbContext.SaveChangesAsync(CancellationToken.None);
    }

    private async Task SearchProviderAsync(TaskItem task, SearchQuery query, IImageMaterialProvider provider, DateTime createdAtUtc, SearchStats stats, CancellationToken cancellationToken)
    {
        var providerLimits = GetProviderLimits(provider.Name);
        if (!providerLimits.Enabled)
        {
            _logger.LogInformation("Skipping disabled provider {ProviderName}", provider.Name);
            return;
        }

        _logger.LogInformation("Provider search starting for task {TaskItemId} query {QueryId} provider {ProviderName} limit {MaxResults}",
            task.Id,
            query.Id,
            provider.Name,
            providerLimits.MaxSearchResults);

        var run = new ProviderSearchRun
        {
            Id = Guid.NewGuid(),
            TaskItemId = task.Id,
            SearchQueryId = query.Id,
            ProviderName = provider.Name,
            QueryText = query.Text,
            Status = ProviderSearchStatus.Running,
            CreatedAtUtc = createdAtUtc,
            StartedAtUtc = DateTime.UtcNow
        };

        _dbContext.ProviderSearchRuns.Add(run);
        // Persist the run immediately so it is visible as Running while the
        // external HTTP call is in flight (no invisible stuck work).
        await _dbContext.SaveChangesAsync(cancellationToken);

        IReadOnlyList<ProviderImageResult> results;
        try
        {
            results = await provider.SearchAsync(new ProviderSearchRequest(task.Id, query.Text, providerLimits.MaxSearchResults, MinWidth: _options.MinWidth, MinHeight: _options.MinHeight), cancellationToken);
            run.Status = ProviderSearchStatus.Succeeded;
            run.CompletedAtUtc = DateTime.UtcNow;
            _logger.LogInformation("Provider search succeeded for task {TaskItemId} query {QueryId} provider {ProviderName} returned {ResultCount} results",
                task.Id,
                query.Id,
                provider.Name,
                results.Count);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            run.Status = ProviderSearchStatus.Failed;
            run.CompletedAtUtc = DateTime.UtcNow;
            run.ErrorMessage = ex.Message;
            _logger.LogWarning(ex, "Provider search failed for {ProviderName} and query {Query}", provider.Name, query.Text);
            stats.ProviderFailures++;
            await _dbContext.SaveChangesAsync(cancellationToken);
            return;
        }

        // Persist status + timing even if downloads later fail or the process dies.
        await _dbContext.SaveChangesAsync(cancellationToken);

        results = ApplyDimensionFilter(provider.Name, results);

        var savedCount = 0;
        foreach (var result in results.Take(providerLimits.MaxDownloads))
        {
            try
            {
                await SaveMaterialAsync(task, run, provider, result, stats, cancellationToken);
                savedCount++;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // One failed asset must not abort the remaining downloads.
                _logger.LogWarning(ex, "Saving material asset failed for provider {ProviderName} asset {AssetId}; continuing with next result", provider.Name, result.AssetId);
            }
        }

        if (savedCount == 0)
        {
            run.ErrorMessage = "No results were returned.";
        }

        stats.AssetsSaved += savedCount;

        _logger.LogInformation("Provider search finished for task {TaskItemId} query {QueryId} provider {ProviderName} saved {SavedCount} assets",
            task.Id,
            query.Id,
            provider.Name,
            savedCount);
    }

    private async Task SaveMaterialAsync(TaskItem task, ProviderSearchRun run, IImageMaterialProvider provider, ProviderImageResult result, SearchStats stats, CancellationToken cancellationToken)
    {
        if (await IsDuplicateAsync(provider.Name, result, cancellationToken))
        {
            _logger.LogInformation("Skipping duplicate asset for provider {ProviderName} with source {SourceUrl}", provider.Name, result.SourceUrl);
            stats.DuplicatesSkipped++;
            return;
        }

        var assetId = string.IsNullOrWhiteSpace(result.AssetId) ? Guid.NewGuid().ToString("N") : result.AssetId;
        var taskRoot = _fileStorageService.EnsureTaskFolderStructure(task.Id);
        var destinationFileName = BuildMaterialFileName(assetId, result.DownloadUrl, result.SourceUrl, result.RawJson, result.Title);
        var destinationPath = Path.Combine(taskRoot, "materials", provider.Name.ToLowerInvariant(), destinationFileName);
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);

        var download = await provider.DownloadAsync(result, destinationPath, cancellationToken);
        if (!download.IsSuccess || string.IsNullOrWhiteSpace(download.LocalPath))
        {
            _logger.LogWarning("Download failed for {ProviderName} asset {AssetId}: {Error}", provider.Name, assetId, download.ErrorMessage);
            return;
        }

        string contentHash;
        await using (var fs = File.OpenRead(download.LocalPath))
            contentHash = Convert.ToHexString(await SHA256.HashDataAsync(fs, cancellationToken)).ToLowerInvariant();

        // Content-hash dedupe: the same bytes must be stored once per task,
        // regardless of which provider they came from.
        var duplicateInTask = await _dbContext.MaterialAssets
            .AsNoTracking()
            .AnyAsync(a => a.TaskItemId == task.Id && a.ContentHashSha256 == contentHash, cancellationToken);
        if (duplicateInTask)
        {
            _logger.LogInformation("Skipping duplicate content (sha256 {Hash}) for provider {ProviderName}", contentHash, provider.Name);
            stats.DuplicatesSkipped++;
            File.Delete(download.LocalPath); // don't keep orphan files
            return;
        }

        var asset = new MaterialAsset
        {
            Id = Guid.NewGuid(),
            TaskItemId = task.Id,
            ProviderSearchRunId = run.Id,
            ProviderName = result.ProviderName,
            AssetId = assetId,
            Title = TrimToMax(result.Title, 300),
            Description = null,
            SourceUrl = TrimToMax(result.SourceUrl, 2000),
            LocalPath = TrimToMax(download.LocalPath, 2000),
            SourceName = TrimToMax(result.SourceName, 200),
            AuthorName = TrimToMax(result.Author, 200),
            LicenseType = TrimToMax(result.License, 200),
            AttributionText = result.AttributionText,
            Width = result.Width,
            Height = result.Height,
            RawJson = result.RawJson,
            ContentHashSha256 = contentHash,
            ReviewStatus = MaterialReviewStatus.New,
            CreatedAtUtc = DateTime.UtcNow
        };

        _dbContext.MaterialAssets.Add(asset);
        run.AssetId ??= asset.AssetId;
        run.SourceUrl ??= asset.SourceUrl;
        // Persist each downloaded asset immediately so a crash loses nothing.
        await _dbContext.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Saved material asset {AssetId} from provider {ProviderName} for task {TaskItemId}", asset.Id, provider.Name, task.Id);
    }

    private static string BuildMaterialFileName(string assetId, string? downloadUrl, string sourceUrl, string? rawJson, string title)
    {
        var extension = ResolveFileExtension(downloadUrl, sourceUrl, rawJson);
        return $"{assetId}{extension}";
    }

    private static string ResolveFileExtension(string? downloadUrl, string sourceUrl, string? rawJson)
    {
        var candidates = new List<string?>
        {
            TryGetExtensionFromUrl(downloadUrl),
            TryGetExtensionFromUrl(sourceUrl),
            TryGetExtensionFromRawJson(rawJson)
        };

        var extension = candidates.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
        return NormalizeExtension(extension);
    }

    private static string? TryGetExtensionFromUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            var pathExtension = Path.GetExtension(uri.LocalPath);
            if (!string.IsNullOrWhiteSpace(pathExtension))
            {
                return pathExtension;
            }
        }

        var trimmed = url.Split('?', '#')[0];
        return Path.GetExtension(trimmed);
    }

    private static string? TryGetExtensionFromRawJson(string? rawJson)
    {
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return null;
        }

        var knownExtensions = new[] { ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp", ".avif", ".svg", ".mp4", ".webm", ".mov" };
        foreach (var extension in knownExtensions)
        {
            if (rawJson.Contains(extension, StringComparison.OrdinalIgnoreCase))
            {
                return extension;
            }
        }

        return null;
    }

    private static string NormalizeExtension(string? extension)
    {
        if (string.IsNullOrWhiteSpace(extension))
        {
            return ".jpg";
        }

        var normalized = extension.Trim();
        if (!normalized.StartsWith('.'))
        {
            normalized = "." + normalized;
        }

        return normalized.ToLowerInvariant();
    }

    private ProviderSearchLimitOptions GetProviderLimits(string providerName)
    {
        return providerName.ToLowerInvariant() switch
        {
            "wikimedia" => _options.Wikimedia,
            "openverse" => _options.Openverse,
            "pexels" => _options.Pexels,
            "pixabay" => _options.Pixabay,
            "coverr" => _options.Coverr,
            _ => new ProviderSearchLimitOptions()
        };
    }

    

    private IReadOnlyList<ProviderImageResult> ApplyDimensionFilter(string providerName, IReadOnlyList<ProviderImageResult> results)
    {
        if (!_options.MinWidth.HasValue && !_options.MinHeight.HasValue)
        {
            return results;
        }

        var before = results.Count;
        var filtered = results.Where(r =>
            (!_options.MinWidth.HasValue || (r.Width ?? 0) >= _options.MinWidth.Value) &&
            (!_options.MinHeight.HasValue || (r.Height ?? 0) >= _options.MinHeight.Value)).ToList();

        _logger.LogInformation(
            "Dimension filter for {ProviderName}: kept {Kept}/{Total} results (min {MinWidth}x{MinHeight})",
            providerName, filtered.Count, before, _options.MinWidth, _options.MinHeight);

        return filtered;
    }

    private async Task<bool> IsDuplicateAsync(string providerName, ProviderImageResult result, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(result.SourceUrl))
        {
            var sourceUrlExists = await _dbContext.MaterialAssets
                .AnyAsync(asset => asset.ProviderName == providerName && asset.SourceUrl == result.SourceUrl, cancellationToken);

            if (sourceUrlExists)
            {
                return true;
            }
        }
        return false;
    }

    private static string TrimToMax(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        value = value.Trim();
        if (value.Length <= maxLength)
        {
            return value;
        }

        return value[..maxLength];
    }

    private IReadOnlyCollection<IImageMaterialProvider> ResolveProviders(IReadOnlyCollection<string>? providerNames)
    {
        var providers = _providerRegistry.GetAll();
        if (providerNames is null || providerNames.Count == 0)
        {
            return providers;
        }

        var selected = providers.Where(p => providerNames.Contains(p.Name, StringComparer.OrdinalIgnoreCase)).ToArray();
        return selected;
    }
}
