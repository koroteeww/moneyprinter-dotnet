using MaterialFinderStudio.Models.Entities;
using MaterialFinderStudio.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MaterialFinderStudio.Tests;

public class TaskServiceTests
{
    [Fact]
    public async Task GenerateSearchTerms_DoesNotCreateProviderSearchRuns()
    {
        using var connection = TestSupport.CreateOpenSqliteConnection();
        await using var dbContext = TestSupport.CreateDbContext(connection);

        var taskItem = TestSupport.CreateTaskItem();
        dbContext.TaskItems.Add(taskItem);
        await dbContext.SaveChangesAsync();

        var taskService = new TaskService(
            dbContext,
            new FakeFileStorageService(),
            new FakeLlmPromptLogWriter(),
            new FakeSearchTermGenerationService(dbContext, queryCount: 2),
            new StubProviderRegistry(new StubImageMaterialProvider()),
            new NoopOrchestrator(),
            new FakeFfmpegRunner(),
            new AttributionBuilder(),
            Microsoft.Extensions.Options.Options.Create(new MaterialFinderStudio.Configuration.ScenarioOptions()),
            Loggers.Null<TaskService>());

        var result = await taskService.GenerateSearchTermsAsync(taskItem.Id);

        Assert.True(result);
        Assert.Equal(2, await dbContext.SearchQueries.CountAsync(q => q.TaskItemId == taskItem.Id));
        Assert.Equal(0, await dbContext.ProviderSearchRuns.CountAsync(r => r.TaskItemId == taskItem.Id));
        Assert.Equal(0, await dbContext.MaterialAssets.CountAsync(a => a.TaskItemId == taskItem.Id));
    }

    [Fact]
    public async Task CleanupOrphanAssets_RemovesOnlyRowsWithoutLocalPath()
    {
        using var connection = TestSupport.CreateOpenSqliteConnection();
        await using var dbContext = TestSupport.CreateDbContext(connection);

        var taskItem = TestSupport.CreateTaskItem();
        var orphanAsset = new MaterialAsset
        {
            Id = Guid.NewGuid(),
            TaskItemId = taskItem.Id,
            ProviderName = "openverse",
            AssetId = "orphan-1",
            Title = "Orphan asset",
            LocalPath = null,
            CreatedAtUtc = DateTime.UtcNow.AddDays(-30)
        };
        var downloadedAsset = new MaterialAsset
        {
            Id = Guid.NewGuid(),
            TaskItemId = taskItem.Id,
            ProviderName = "openverse",
            AssetId = "downloaded-1",
            Title = "Downloaded asset",
            LocalPath = Path.Combine(Path.GetTempPath(), "mfs-tests", "downloaded-1.jpg"),
            CreatedAtUtc = DateTime.UtcNow.AddDays(-30)
        };

        dbContext.TaskItems.Add(taskItem);
        dbContext.MaterialAssets.AddRange(orphanAsset, downloadedAsset);
        await dbContext.SaveChangesAsync();

        var taskService = new TaskService(
            dbContext,
            new FakeFileStorageService(),
            new FakeLlmPromptLogWriter(),
            new FakeSearchTermGenerationService(dbContext, queryCount: 0),
            new StubProviderRegistry(new StubImageMaterialProvider()),
            new NoopOrchestrator(),
            new FakeFfmpegRunner(),
            new AttributionBuilder(),
            Microsoft.Extensions.Options.Options.Create(new MaterialFinderStudio.Configuration.ScenarioOptions()),
            Loggers.Null<TaskService>());

        var removed = await taskService.CleanupOrphanMaterialAssetsAsync(taskItem.Id);

        Assert.Equal(1, removed);
        var remainingIds = await dbContext.MaterialAssets
            .Where(a => a.TaskItemId == taskItem.Id)
            .Select(a => a.Id)
            .ToListAsync();
        Assert.Single(remainingIds);
        Assert.Equal(downloadedAsset.Id, remainingIds.Single());
    }

    [Fact]
    public async Task CleanupOrphanAssets_KeepsRecentRowsWithoutLocalPath()
    {
        using var connection = TestSupport.CreateOpenSqliteConnection();
        await using var dbContext = TestSupport.CreateDbContext(connection);

        var taskItem = TestSupport.CreateTaskItem();
        var recentOrphan = new MaterialAsset
        {
            Id = Guid.NewGuid(),
            TaskItemId = taskItem.Id,
            ProviderName = "openverse",
            AssetId = "recent-orphan",
            Title = "Recent orphan asset",
            LocalPath = null,
            // Created after the Slice A2 cutoff: must NOT be deleted by the legacy cleanup.
            CreatedAtUtc = DateTime.UtcNow.AddMinutes(-1)
        };

        dbContext.TaskItems.Add(taskItem);
        dbContext.MaterialAssets.Add(recentOrphan);
        await dbContext.SaveChangesAsync();

        var taskService = new TaskService(
            dbContext,
            new FakeFileStorageService(),
            new FakeLlmPromptLogWriter(),
            new FakeSearchTermGenerationService(dbContext, queryCount: 0),
            new StubProviderRegistry(new StubImageMaterialProvider()),
            new NoopOrchestrator(),
            new FakeFfmpegRunner(),
            new AttributionBuilder(),
            Microsoft.Extensions.Options.Options.Create(new MaterialFinderStudio.Configuration.ScenarioOptions()),
            Loggers.Null<TaskService>());

        var removed = await taskService.CleanupOrphanMaterialAssetsAsync(taskItem.Id);

        Assert.Equal(0, removed);
        Assert.Equal(1, await dbContext.MaterialAssets.CountAsync(a => a.TaskItemId == taskItem.Id));
    }

    [Fact]
    public async Task BackfillComputesHashesAndRemovesMissingFiles()
    {
        using var connection = TestSupport.CreateOpenSqliteConnection();
        await using var dbContext = TestSupport.CreateDbContext(connection);

        var realFilePath = Path.Combine(Path.GetTempPath(), "mfs-tests", $"backfill-{Guid.NewGuid():N}.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(realFilePath)!);
        await File.WriteAllBytesAsync(realFilePath, new byte[] { 0x10, 0x20, 0x30, 0x40 });

        var missingFilePath = Path.Combine(Path.GetTempPath(), "mfs-tests", $"missing-{Guid.NewGuid():N}.jpg");

        var taskItem = TestSupport.CreateTaskItem();
        var assetWithFile = new MaterialAsset
        {
            Id = Guid.NewGuid(),
            TaskItemId = taskItem.Id,
            ProviderName = "openverse",
            AssetId = "with-file",
            Title = "Asset with file",
            LocalPath = realFilePath,
            ContentHashSha256 = null,
            CreatedAtUtc = DateTime.UtcNow
        };
        var assetWithMissingFile = new MaterialAsset
        {
            Id = Guid.NewGuid(),
            TaskItemId = taskItem.Id,
            ProviderName = "openverse",
            AssetId = "missing-file",
            Title = "Asset with missing file",
            LocalPath = missingFilePath,
            ContentHashSha256 = null,
            CreatedAtUtc = DateTime.UtcNow
        };

        dbContext.TaskItems.Add(taskItem);
        dbContext.MaterialAssets.AddRange(assetWithFile, assetWithMissingFile);
        await dbContext.SaveChangesAsync();

        try
        {
            var taskService = new TaskService(
                dbContext,
                new FakeFileStorageService(),
                new FakeLlmPromptLogWriter(),
                new FakeSearchTermGenerationService(dbContext, queryCount: 0),
                new StubProviderRegistry(new StubImageMaterialProvider()),
                new NoopOrchestrator(),
                new FakeFfmpegRunner(),
                new AttributionBuilder(),
                Microsoft.Extensions.Options.Options.Create(new MaterialFinderStudio.Configuration.ScenarioOptions()),
                Loggers.Null<TaskService>());

            var result = await taskService.BackfillContentHashesAsync(taskItem.Id);

            Assert.Equal(1, result.HashesComputed);
            Assert.Equal(1, result.BrokenRowsRemoved);

            var remainingAssets = await dbContext.MaterialAssets
                .AsNoTracking()
                .Where(a => a.TaskItemId == taskItem.Id)
                .ToListAsync();

            var remaining = Assert.Single(remainingAssets);
            Assert.Equal(assetWithFile.Id, remaining.Id);
            Assert.Matches("^[0-9a-f]{64}$", remaining.ContentHashSha256);
        }
        finally
        {
            File.Delete(realFilePath);
        }
    }
}
