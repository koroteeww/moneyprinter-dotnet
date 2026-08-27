using MaterialFinderStudio.Models.Entities;
using MaterialFinderStudio.Providers.Materials;
using MaterialFinderStudio.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MaterialFinderStudio.Tests;

public class MaterialSearchOrchestratorTests
{
    [Fact]
    public async Task Search_CreatesDownloadedAssets()
    {
        using var connection = TestSupport.CreateOpenSqliteConnection();
        await using var dbContext = TestSupport.CreateDbContext(connection);

        var taskItem = TestSupport.CreateTaskItem();
        taskItem.SearchQueries.Add(new SearchQuery
        {
            Id = Guid.NewGuid(),
            TaskItemId = taskItem.Id,
            QueryType = Models.Enums.SearchQueryType.Primary,
            Text = "world cup stadium",
            SortOrder = 0,
            CreatedAtUtc = DateTime.UtcNow
        });

        dbContext.TaskItems.Add(taskItem);
        await dbContext.SaveChangesAsync();

        var provider = new StubImageMaterialProvider { ResultCount = 2 };
        var fileStorage = new FakeFileStorageService();
        var orchestrator = new MaterialSearchOrchestrator(
            dbContext,
            new StubProviderRegistry(provider),
            fileStorage,
            Options.DefaultSearch(),
            Loggers.Null<MaterialSearchOrchestrator>());

        var result = await orchestrator.SearchAsync(taskItem.Id, new[] { StubImageMaterialProvider.ProviderName });

        Assert.True(result);

        var assets = await dbContext.MaterialAssets
            .Where(a => a.TaskItemId == taskItem.Id)
            .ToListAsync();

        Assert.Equal(2, assets.Count);
        foreach (var asset in assets)
        {
            Assert.False(string.IsNullOrWhiteSpace(asset.LocalPath));
            Assert.True(File.Exists(asset.LocalPath), $"Expected downloaded file to exist at '{asset.LocalPath}'");
            Assert.Contains($"{fileStorage.GetTaskRootPath(taskItem.Id)}", asset.LocalPath);
            Assert.Contains("materials", asset.LocalPath);
        }

        Assert.Equal(assets.Count, provider.DownloadedPaths.Count);
        Assert.All(await dbContext.ProviderSearchRuns.Where(r => r.TaskItemId == taskItem.Id).ToListAsync(),
            run => Assert.Equal(Models.Enums.ProviderSearchStatus.Succeeded, run.Status));
    }

    [Fact]
    public async Task ProviderSkippedWhenAssetCountReachesConfiguredCap()
    {
        using var connection = TestSupport.CreateOpenSqliteConnection();
        await using var dbContext = TestSupport.CreateDbContext(connection);

        var taskItem = SeedTaskWithQuery("world cup stadium");
        dbContext.TaskItems.Add(taskItem);
        var seedRun = SeedRun(taskItem);
        dbContext.ProviderSearchRuns.Add(seedRun);
        dbContext.MaterialAssets.AddRange(
            SeedAsset(taskItem.Id, seedRun.Id, "existing-1"),
            SeedAsset(taskItem.Id, seedRun.Id, "existing-2"),
            SeedAsset(taskItem.Id, seedRun.Id, "existing-3"),
            SeedAsset(taskItem.Id, seedRun.Id, "existing-4"),
            SeedAsset(taskItem.Id, seedRun.Id, "existing-5"));
        await dbContext.SaveChangesAsync();

        // Cap equals the existing count -> the provider must be skipped even
        // though the legacy hardcoded limit (10) would have allowed the run.
        var provider = new StubImageMaterialProvider { ResultCount = 2 };
        var orchestrator = new MaterialSearchOrchestrator(
            dbContext,
            new StubProviderRegistry(provider),
            new FakeFileStorageService(),
            Options.SearchWithCap(maxAssetsPerProviderPerTask: 5),
            Loggers.Null<MaterialSearchOrchestrator>());

        var result = await orchestrator.SearchAsync(taskItem.Id, new[] { StubImageMaterialProvider.ProviderName });

        Assert.True(result);
        Assert.Empty(provider.DownloadedPaths);
        Assert.Equal(5, await dbContext.MaterialAssets.CountAsync(a => a.TaskItemId == taskItem.Id));
        // Only the seeded run exists; the cap skip must not create a new run.
        var runs = await dbContext.ProviderSearchRuns.Where(r => r.TaskItemId == taskItem.Id).ToListAsync();
        var run = Assert.Single(runs);
        Assert.Equal(seedRun.Id, run.Id);
    }

    [Fact]
    public async Task ProviderRunsWhenBelowConfiguredCap()
    {
        using var connection = TestSupport.CreateOpenSqliteConnection();
        await using var dbContext = TestSupport.CreateDbContext(connection);

        var taskItem = SeedTaskWithQuery("world cup ball");
        dbContext.TaskItems.Add(taskItem);
        var seedRun = SeedRun(taskItem);
        dbContext.ProviderSearchRuns.Add(seedRun);
        dbContext.MaterialAssets.AddRange(
            SeedAsset(taskItem.Id, seedRun.Id, "existing-1"),
            SeedAsset(taskItem.Id, seedRun.Id, "existing-2"));
        await dbContext.SaveChangesAsync();

        var provider = new StubImageMaterialProvider { ResultCount = 1 };
        var orchestrator = new MaterialSearchOrchestrator(
            dbContext,
            new StubProviderRegistry(provider),
            new FakeFileStorageService(),
            Options.SearchWithCap(maxAssetsPerProviderPerTask: 3),
            Loggers.Null<MaterialSearchOrchestrator>());

        var result = await orchestrator.SearchAsync(taskItem.Id, new[] { StubImageMaterialProvider.ProviderName });

        Assert.True(result);
        Assert.Single(provider.DownloadedPaths);
        Assert.Equal(3, await dbContext.MaterialAssets.CountAsync(a => a.TaskItemId == taskItem.Id));
        // The seeded run plus exactly one new run created by this search.
        var runs = await dbContext.ProviderSearchRuns
            .AsNoTracking()
            .Where(r => r.TaskItemId == taskItem.Id)
            .ToListAsync();
        Assert.Equal(2, runs.Count);
        var newRun = Assert.Single(runs, r => r.Id != seedRun.Id);
        Assert.Equal(Models.Enums.ProviderSearchStatus.Succeeded, newRun.Status);
    }

    private static TaskItem SeedTaskWithQuery(string queryText)
    {
        var taskItem = TestSupport.CreateTaskItem();
        taskItem.SearchQueries.Add(new SearchQuery
        {
            Id = Guid.NewGuid(),
            TaskItemId = taskItem.Id,
            QueryType = Models.Enums.SearchQueryType.Primary,
            Text = queryText,
            SortOrder = 0,
            CreatedAtUtc = DateTime.UtcNow
        });
        return taskItem;
    }

    private static ProviderSearchRun SeedRun(TaskItem taskItem) => new()
    {
        Id = Guid.NewGuid(),
        TaskItemId = taskItem.Id,
        SearchQueryId = taskItem.SearchQueries.Single().Id,
        ProviderName = StubImageMaterialProvider.ProviderName,
        QueryText = "seed query",
        Status = Models.Enums.ProviderSearchStatus.Succeeded,
        CreatedAtUtc = DateTime.UtcNow,
        StartedAtUtc = DateTime.UtcNow
    };

    private static MaterialAsset SeedAsset(Guid taskItemId, Guid providerSearchRunId, string assetId) => new()
    {
        Id = Guid.NewGuid(),
        TaskItemId = taskItemId,
        ProviderSearchRunId = providerSearchRunId,
        ProviderName = StubImageMaterialProvider.ProviderName,
        AssetId = assetId,
        Title = $"Seed asset {assetId}",
        SourceUrl = "https://example.com/source",
        LocalPath = Path.Combine(Path.GetTempPath(), $"{assetId}.jpg"),
        SourceName = "Example",
        AuthorName = "Example Author",
        LicenseType = "CC0",
        AttributionText = "Example Author / Example",
        ReviewStatus = Models.Enums.MaterialReviewStatus.New,
        CreatedAtUtc = DateTime.UtcNow
    };

    [Fact]
    public async Task RunRowPersistedBeforeExternalCall()
    {
        using var connection = TestSupport.CreateOpenSqliteConnection();
        await using var dbContext = TestSupport.CreateDbContext(connection);
        await using var observerContext = TestSupport.CreateDbContext(connection);

        var taskItem = TestSupport.CreateTaskItem();
        taskItem.SearchQueries.Add(new SearchQuery
        {
            Id = Guid.NewGuid(),
            TaskItemId = taskItem.Id,
            QueryType = Models.Enums.SearchQueryType.Primary,
            Text = "world cup ball",
            SortOrder = 0,
            CreatedAtUtc = DateTime.UtcNow
        });

        dbContext.TaskItems.Add(taskItem);
        await dbContext.SaveChangesAsync();

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new BlockingImageMaterialProvider(gate.Task);
        var orchestrator = new MaterialSearchOrchestrator(
            dbContext,
            new StubProviderRegistry(provider),
            new FakeFileStorageService(),
            Options.DefaultSearch(),
            Loggers.Null<MaterialSearchOrchestrator>());

        var searchTask = orchestrator.SearchAsync(taskItem.Id, new[] { BlockingImageMaterialProvider.ProviderName });

        // Poll the database through a separate context so only actually-persisted
        // rows are visible (the orchestrator's tracked entities are not visible here).
        var runningRunSeen = false;
        for (var attempt = 0; attempt < 200 && !runningRunSeen; attempt++)
        {
            runningRunSeen = await observerContext.ProviderSearchRuns
                .AsNoTracking()
                .AnyAsync(r => r.TaskItemId == taskItem.Id && r.Status == Models.Enums.ProviderSearchStatus.Running);
            if (!runningRunSeen)
            {
                await Task.Delay(25);
            }
        }

        Assert.True(runningRunSeen, "Expected a ProviderSearchRun row with status Running to be persisted before the external call completed.");

        gate.SetResult();
        var result = await searchTask;

        Assert.True(result);
        var run = await observerContext.ProviderSearchRuns.AsNoTracking().SingleAsync(r => r.TaskItemId == taskItem.Id);
        Assert.Equal(Models.Enums.ProviderSearchStatus.Succeeded, run.Status);
    }

    [Fact]
    public async Task FailedProviderDoesNotLosePreviousRuns()
    {
        using var connection = TestSupport.CreateOpenSqliteConnection();
        await using var dbContext = TestSupport.CreateDbContext(connection);

        var taskItem = TestSupport.CreateTaskItem();
        taskItem.SearchQueries.Add(new SearchQuery
        {
            Id = Guid.NewGuid(),
            TaskItemId = taskItem.Id,
            QueryType = Models.Enums.SearchQueryType.Primary,
            Text = "world cup trophy",
            SortOrder = 0,
            CreatedAtUtc = DateTime.UtcNow
        });

        dbContext.TaskItems.Add(taskItem);
        await dbContext.SaveChangesAsync();

        var goodProvider = new StubImageMaterialProvider { ResultCount = 1 };
        var badProvider = new ThrowingImageMaterialProvider();
        var fileStorage = new FakeFileStorageService();
        var orchestrator = new MaterialSearchOrchestrator(
            dbContext,
            new StubProviderRegistry(goodProvider, badProvider),
            fileStorage,
            Options.DefaultSearch(),
            Loggers.Null<MaterialSearchOrchestrator>());

        var result = await orchestrator.SearchAsync(
            taskItem.Id,
            new[] { StubImageMaterialProvider.ProviderName, ThrowingImageMaterialProvider.ProviderName });

        Assert.True(result);

        var runs = await dbContext.ProviderSearchRuns
            .AsNoTracking()
            .Where(r => r.TaskItemId == taskItem.Id)
            .ToListAsync();

        var goodRun = runs.Single(r => r.ProviderName == StubImageMaterialProvider.ProviderName);
        var badRun = runs.Single(r => r.ProviderName == ThrowingImageMaterialProvider.ProviderName);

        Assert.Equal(Models.Enums.ProviderSearchStatus.Succeeded, goodRun.Status);
        Assert.Equal(Models.Enums.ProviderSearchStatus.Failed, badRun.Status);
        Assert.False(string.IsNullOrWhiteSpace(badRun.ErrorMessage));

        var assets = await dbContext.MaterialAssets
            .AsNoTracking()
            .Where(a => a.TaskItemId == taskItem.Id)
            .ToListAsync();

        var asset = Assert.Single(assets);
        Assert.Equal(goodRun.Id, asset.ProviderSearchRunId);
        Assert.True(File.Exists(asset.LocalPath), $"Expected downloaded file at '{asset.LocalPath}'");
    }

    [Fact]
    public async Task DownloadFailureIsSkippedNotFatal()
    {
        using var connection = TestSupport.CreateOpenSqliteConnection();
        await using var dbContext = TestSupport.CreateDbContext(connection);

        var taskItem = TestSupport.CreateTaskItem();
        taskItem.SearchQueries.Add(new SearchQuery
        {
            Id = Guid.NewGuid(),
            TaskItemId = taskItem.Id,
            QueryType = Models.Enums.SearchQueryType.Primary,
            Text = "world cup fans",
            SortOrder = 0,
            CreatedAtUtc = DateTime.UtcNow
        });

        dbContext.TaskItems.Add(taskItem);
        await dbContext.SaveChangesAsync();

        var provider = new FlakyDownloadImageMaterialProvider(failingAssetId: "asset-1");
        var orchestrator = new MaterialSearchOrchestrator(
            dbContext,
            new StubProviderRegistry(provider),
            new FakeFileStorageService(),
            Options.DefaultSearch(),
            Loggers.Null<MaterialSearchOrchestrator>());

        var result = await orchestrator.SearchAsync(taskItem.Id, new[] { FlakyDownloadImageMaterialProvider.ProviderName });

        Assert.True(result);

        var run = await dbContext.ProviderSearchRuns
            .AsNoTracking()
            .SingleAsync(r => r.TaskItemId == taskItem.Id);
        Assert.Equal(Models.Enums.ProviderSearchStatus.Succeeded, run.Status);

        var assets = await dbContext.MaterialAssets
            .AsNoTracking()
            .Where(a => a.TaskItemId == taskItem.Id)
            .ToListAsync();

        var asset = Assert.Single(assets);
        Assert.Equal("asset-0", asset.AssetId);
        Assert.True(File.Exists(asset.LocalPath), $"Expected downloaded file at '{asset.LocalPath}'");
    }

    [Fact]
    public async Task DimensionFilterDropsSmallImagesOnly()
    {
        using var connection = TestSupport.CreateOpenSqliteConnection();
        await using var dbContext = TestSupport.CreateDbContext(connection);

        var taskItem = TestSupport.CreateTaskItem();
        taskItem.SearchQueries.Add(new SearchQuery
        {
            Id = Guid.NewGuid(),
            TaskItemId = taskItem.Id,
            QueryType = Models.Enums.SearchQueryType.Primary,
            Text = "world cup stadium",
            SortOrder = 0,
            CreatedAtUtc = DateTime.UtcNow
        });

        dbContext.TaskItems.Add(taskItem);
        await dbContext.SaveChangesAsync();

        var provider = new SizedImageMaterialProvider();
        var options = Microsoft.Extensions.Options.Options.Create(new Configuration.MaterialSearchOptions { MinWidth = 1200 });
        var orchestrator = new MaterialSearchOrchestrator(
            dbContext,
            new StubProviderRegistry(provider),
            new FakeFileStorageService(),
            options,
            Loggers.Null<MaterialSearchOrchestrator>());

        var result = await orchestrator.SearchAsync(taskItem.Id, new[] { SizedImageMaterialProvider.ProviderName });

        Assert.True(result);

        var assets = await dbContext.MaterialAssets
            .AsNoTracking()
            .Where(a => a.TaskItemId == taskItem.Id)
            .ToListAsync();

        // Only the 1600x900 result survives; the 400x300 one is filtered out.
        var savedAsset = Assert.Single(assets);
        Assert.Equal("sized-large", savedAsset.AssetId);
        Assert.Equal(1600, savedAsset.Width);
        Assert.Equal(900, savedAsset.Height);
        Assert.True(File.Exists(savedAsset.LocalPath), $"Expected downloaded file at '{savedAsset.LocalPath}'");

        // The run row stays log-friendly and intact despite filtering.
        var run = await dbContext.ProviderSearchRuns
            .AsNoTracking()
            .SingleAsync(r => r.TaskItemId == taskItem.Id);
        Assert.Equal(Models.Enums.ProviderSearchStatus.Succeeded, run.Status);
    }

    [Fact]
    public async Task DimensionFilterDisabledByDefault()
    {
        using var connection = TestSupport.CreateOpenSqliteConnection();
        await using var dbContext = TestSupport.CreateDbContext(connection);

        var taskItem = TestSupport.CreateTaskItem();
        taskItem.SearchQueries.Add(new SearchQuery
        {
            Id = Guid.NewGuid(),
            TaskItemId = taskItem.Id,
            QueryType = Models.Enums.SearchQueryType.Primary,
            Text = "world cup fans",
            SortOrder = 0,
            CreatedAtUtc = DateTime.UtcNow
        });

        dbContext.TaskItems.Add(taskItem);
        await dbContext.SaveChangesAsync();

        var provider = new SizedImageMaterialProvider();
        // Default options: MinWidth/MinHeight are null, so nothing is filtered.
        var orchestrator = new MaterialSearchOrchestrator(
            dbContext,
            new StubProviderRegistry(provider),
            new FakeFileStorageService(),
            Options.DefaultSearch(),
            Loggers.Null<MaterialSearchOrchestrator>());

        var result = await orchestrator.SearchAsync(taskItem.Id, new[] { SizedImageMaterialProvider.ProviderName });

        Assert.True(result);

        var assets = await dbContext.MaterialAssets
            .AsNoTracking()
            .Where(a => a.TaskItemId == taskItem.Id)
            .ToListAsync();

        Assert.Equal(2, assets.Count);
        Assert.All(assets, asset =>
        {
            Assert.NotNull(asset.Width);
            Assert.NotNull(asset.Height);
        });
    }

    [Fact]
    public async Task CrossProviderDuplicateIsSkipped()
    {
        using var connection = TestSupport.CreateOpenSqliteConnection();
        await using var dbContext = TestSupport.CreateDbContext(connection);

        var taskItem = TestSupport.CreateTaskItem();
        taskItem.SearchQueries.Add(new SearchQuery
        {
            Id = Guid.NewGuid(),
            TaskItemId = taskItem.Id,
            QueryType = Models.Enums.SearchQueryType.Primary,
            Text = "world cup stadium",
            SortOrder = 0,
            CreatedAtUtc = DateTime.UtcNow
        });

        dbContext.TaskItems.Add(taskItem);
        await dbContext.SaveChangesAsync();

        // Two distinct providers whose downloads write identical bytes.
        var providerA = new IdenticalBytesImageMaterialProvider("identical-a") { ResultCount = 1 };
        var providerB = new IdenticalBytesImageMaterialProvider("identical-b") { ResultCount = 1 };
        var orchestrator = new MaterialSearchOrchestrator(
            dbContext,
            new StubProviderRegistry(providerA, providerB),
            new FakeFileStorageService(),
            Options.DefaultSearch(),
            Loggers.Null<MaterialSearchOrchestrator>());

        var result = await orchestrator.SearchAsync(
            taskItem.Id,
            new[] { providerA.Name, providerB.Name });

        Assert.True(result);

        var assets = await dbContext.MaterialAssets
            .AsNoTracking()
            .Where(a => a.TaskItemId == taskItem.Id)
            .ToListAsync();

        Assert.Single(assets);
        Assert.Equal(providerA.Name, assets[0].ProviderName);
        Assert.Matches("^[0-9a-f]{64}$", assets[0].ContentHashSha256);

        // Both providers actually downloaded, but the duplicate's temp file was deleted.
        var downloadedPath = Assert.Single(providerB.DownloadedPaths);
        Assert.False(File.Exists(downloadedPath), "Expected the duplicate download's temp file to be deleted.");
        Assert.True(File.Exists(Assert.Single(providerA.DownloadedPaths)));

        // The second provider's run still completed normally — it just saved no new asset.
        var runs = await dbContext.ProviderSearchRuns
            .AsNoTracking()
            .Where(r => r.TaskItemId == taskItem.Id)
            .ToListAsync();
        Assert.Equal(2, runs.Count);
        Assert.All(runs, run => Assert.Equal(Models.Enums.ProviderSearchStatus.Succeeded, run.Status));
    }

    [Fact]
    public async Task SameBytesWithinProviderIsSkipped()
    {
        using var connection = TestSupport.CreateOpenSqliteConnection();
        await using var dbContext = TestSupport.CreateDbContext(connection);

        var taskItem = TestSupport.CreateTaskItem();
        taskItem.SearchQueries.Add(new SearchQuery
        {
            Id = Guid.NewGuid(),
            TaskItemId = taskItem.Id,
            QueryType = Models.Enums.SearchQueryType.Primary,
            Text = "world cup ball",
            SortOrder = 0,
            CreatedAtUtc = DateTime.UtcNow
        });

        dbContext.TaskItems.Add(taskItem);
        await dbContext.SaveChangesAsync();

        // One provider returning two results that download identical bytes
        // (distinct asset ids / source urls, so only the content hash can catch it).
        var provider = new IdenticalBytesImageMaterialProvider { ResultCount = 2 };
        var orchestrator = new MaterialSearchOrchestrator(
            dbContext,
            new StubProviderRegistry(provider),
            new FakeFileStorageService(),
            Options.DefaultSearch(),
            Loggers.Null<MaterialSearchOrchestrator>());

        var result = await orchestrator.SearchAsync(taskItem.Id, new[] { provider.Name });

        Assert.True(result);

        var assets = await dbContext.MaterialAssets
            .AsNoTracking()
            .Where(a => a.TaskItemId == taskItem.Id)
            .ToListAsync();

        Assert.Single(assets);
        Assert.Equal(2, provider.DownloadedPaths.Count);
        Assert.False(File.Exists(provider.DownloadedPaths[1]), "Expected the duplicate download's temp file to be deleted.");
    }
}

/// <summary>
/// Provider returning one large (1600x900) and one small (400x300) result.
/// </summary>
public sealed class SizedImageMaterialProvider : IImageMaterialProvider
{
    public const string ProviderName = "sizedprovider";

    public string Name => ProviderName;

    public string SourceName => "Sized Source";

    public Task<IReadOnlyList<ProviderImageResult>> SearchAsync(ProviderSearchRequest request, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ProviderImageResult> results = new List<ProviderImageResult>
        {
            new(
                ProviderName: Name,
                AssetId: "sized-large",
                SourceUrl: $"https://example.com/{Name}/{request.Query}/large",
                PreviewUrl: $"https://example.com/{Name}/{request.Query}/large/preview",
                DownloadUrl: null,
                Title: "Large image",
                Author: "Sized Author",
                License: "CC0",
                LicenseUrl: "https://creativecommons.org/publicdomain/zero/1.0/",
                AttributionText: "Photo by Sized Author / Sized Source (CC0)",
                SourceName: SourceName,
                Query: request.Query,
                Width: 1600,
                Height: 900),
            new(
                ProviderName: Name,
                AssetId: "sized-small",
                SourceUrl: $"https://example.com/{Name}/{request.Query}/small",
                PreviewUrl: $"https://example.com/{Name}/{request.Query}/small/preview",
                DownloadUrl: null,
                Title: "Small image",
                Author: "Sized Author",
                License: "CC0",
                LicenseUrl: "https://creativecommons.org/publicdomain/zero/1.0/",
                AttributionText: "Photo by Sized Author / Sized Source (CC0)",
                SourceName: SourceName,
                Query: request.Query,
                Width: 400,
                Height: 300)
        };

        return Task.FromResult(results);
    }

    public Task<DownloadResult> DownloadAsync(ProviderImageResult image, string destinationPath, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        // Per-asset bytes so both results survive content-hash dedupe.
        var content = System.Text.Encoding.UTF8.GetBytes($"sized-image-bytes-{image.AssetId}");
        File.WriteAllBytes(destinationPath, content);
        return Task.FromResult(DownloadResult.Success(destinationPath, content.LongLength, "image/png"));
    }
}

/// <summary>
/// Provider whose SearchAsync blocks until the released task completes,
/// used to prove the Running row is persisted before the external call finishes.
/// </summary>
public sealed class BlockingImageMaterialProvider : IImageMaterialProvider
{
    public const string ProviderName = "blockingprovider";

    private readonly Task _gate;

    public BlockingImageMaterialProvider(Task gate) => _gate = gate;

    public string Name => ProviderName;

    public string SourceName => "Blocking Source";

    public async Task<IReadOnlyList<ProviderImageResult>> SearchAsync(ProviderSearchRequest request, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        return new List<ProviderImageResult>
        {
            new(
                ProviderName: Name,
                AssetId: "blocking-0",
                SourceUrl: $"https://example.com/{Name}/{request.Query}/0",
                PreviewUrl: $"https://example.com/{Name}/{request.Query}/0/preview",
                DownloadUrl: null,
                Title: "Blocking image 0",
                Author: "Blocking Author",
                License: "CC0",
                LicenseUrl: "https://creativecommons.org/publicdomain/zero/1.0/",
                AttributionText: "Photo by Blocking Author / Blocking Source (CC0)",
                SourceName: SourceName,
                Query: request.Query)
        };
    }

    public Task<DownloadResult> DownloadAsync(ProviderImageResult image, string destinationPath, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        File.WriteAllBytes(destinationPath, new byte[] { 0x01, 0x02 });
        return Task.FromResult(DownloadResult.Success(destinationPath, 2, "image/png"));
    }
}

/// <summary>
/// Provider whose SearchAsync always throws, simulating an external API failure.
/// </summary>
public sealed class ThrowingImageMaterialProvider : IImageMaterialProvider
{
    public const string ProviderName = "throwingprovider";

    public string Name => ProviderName;

    public string SourceName => "Throwing Source";

    public Task<IReadOnlyList<ProviderImageResult>> SearchAsync(ProviderSearchRequest request, CancellationToken cancellationToken = default)
        => throw new HttpRequestException("Simulated provider outage");

    public Task<DownloadResult> DownloadAsync(ProviderImageResult image, string destinationPath, CancellationToken cancellationToken = default)
        => throw new InvalidOperationException("Download should never be called when search throws.");
}

/// <summary>
/// Provider returning two results where the download fails for one specific asset.
/// </summary>
public sealed class FlakyDownloadImageMaterialProvider : IImageMaterialProvider
{
    public const string ProviderName = "flakydownloadprovider";

    private readonly string _failingAssetId;

    public FlakyDownloadImageMaterialProvider(string failingAssetId) => _failingAssetId = failingAssetId;

    public string Name => ProviderName;

    public string SourceName => "Flaky Source";

    public Task<IReadOnlyList<ProviderImageResult>> SearchAsync(ProviderSearchRequest request, CancellationToken cancellationToken = default)
    {
        var results = new List<ProviderImageResult>();
        for (var i = 0; i < 2; i++)
        {
            results.Add(new ProviderImageResult(
                ProviderName: Name,
                AssetId: $"asset-{i}",
                SourceUrl: $"https://example.com/{Name}/{request.Query}/{i}",
                PreviewUrl: $"https://example.com/{Name}/{request.Query}/{i}/preview",
                DownloadUrl: null,
                Title: $"Flaky image {i}",
                Author: "Flaky Author",
                License: "CC0",
                LicenseUrl: "https://creativecommons.org/publicdomain/zero/1.0/",
                AttributionText: $"Photo by Flaky Author / Flaky Source (CC0) - image {i}",
                SourceName: SourceName,
                Query: request.Query));
        }

        return Task.FromResult<IReadOnlyList<ProviderImageResult>>(results);
    }

    public Task<DownloadResult> DownloadAsync(ProviderImageResult image, string destinationPath, CancellationToken cancellationToken = default)
    {
        if (image.AssetId == _failingAssetId)
        {
            return Task.FromResult(DownloadResult.Failure("Simulated network failure during download"));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        File.WriteAllBytes(destinationPath, new byte[] { 0x03, 0x04 });
        return Task.FromResult(DownloadResult.Success(destinationPath, 2, "image/png"));
    }
}
