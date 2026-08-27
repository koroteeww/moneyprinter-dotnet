using MaterialFinderStudio.Configuration;
using MaterialFinderStudio.Controllers;
using MaterialFinderStudio.Data;
using MaterialFinderStudio.Models.Entities;
using MaterialFinderStudio.Models.Enums;
using MaterialFinderStudio.Providers.Storage;
using MaterialFinderStudio.Services;
using MaterialFinderStudio.ViewModels.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace MaterialFinderStudio.Tests;

public class TasksControllerTests
{
    [Fact]
    public async Task MaterialImageServesOwnedAssetWithImageExtension()
    {
        using var connection = TestSupport.CreateOpenSqliteConnection();
        await using var dbContext = TestSupport.CreateDbContext(connection);

        var taskItem = TestSupport.CreateTaskItem();
        var imagePath = Path.Combine(Path.GetTempPath(), "mfs-tests-materialimage", Guid.NewGuid().ToString("N") + ".jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(imagePath)!);
        await File.WriteAllTextAsync(imagePath, "fake jpg bytes");

        dbContext.TaskItems.Add(taskItem);
        dbContext.MaterialAssets.Add(new MaterialAsset
        {
            Id = Guid.NewGuid(),
            TaskItemId = taskItem.Id,
            ProviderName = "pexels",
            AssetId = "asset-1",
            Title = "Test image",
            LocalPath = imagePath,
            CreatedAtUtc = DateTime.UtcNow
        });
        await dbContext.SaveChangesAsync();

        var controller = CreateController(dbContext);

        var assetId = await dbContext.MaterialAssets.Select(a => a.Id).SingleAsync();
        var result = await controller.MaterialImage(taskItem.Id, assetId, CancellationToken.None);

        Assert.IsAssignableFrom<FileResult>(result);
    }

    [Fact]
    public async Task MaterialImageRejectsOtherTasksAsset()
    {
        using var connection = TestSupport.CreateOpenSqliteConnection();
        await using var dbContext = TestSupport.CreateDbContext(connection);

        var taskItem = TestSupport.CreateTaskItem();
        var otherTaskItem = TestSupport.CreateTaskItem();

        dbContext.TaskItems.Add(taskItem);
        dbContext.TaskItems.Add(otherTaskItem);
        dbContext.MaterialAssets.Add(new MaterialAsset
        {
            Id = Guid.NewGuid(),
            TaskItemId = otherTaskItem.Id,
            ProviderName = "pexels",
            AssetId = "asset-1",
            Title = "Other task image",
            LocalPath = Path.Combine(Path.GetTempPath(), "whatever.jpg"),
            CreatedAtUtc = DateTime.UtcNow
        });
        await dbContext.SaveChangesAsync();

        var controller = CreateController(dbContext);

        var assetId = await dbContext.MaterialAssets.Select(a => a.Id).SingleAsync();
        var result = await controller.MaterialImage(taskItem.Id, assetId, CancellationToken.None);

        Assert.IsAssignableFrom<NotFoundResult>(result);
    }

    [Fact]
    public async Task MaterialImageRejectsNonImageExtensions()
    {
        using var connection = TestSupport.CreateOpenSqliteConnection();
        await using var dbContext = TestSupport.CreateDbContext(connection);

        var taskItem = TestSupport.CreateTaskItem();
        var videoPath = Path.Combine(Path.GetTempPath(), "mfs-tests-materialimage", Guid.NewGuid().ToString("N") + ".mp4");

        dbContext.TaskItems.Add(taskItem);
        dbContext.MaterialAssets.Add(new MaterialAsset
        {
            Id = Guid.NewGuid(),
            TaskItemId = taskItem.Id,
            ProviderName = "coverr",
            AssetId = "video-1",
            Title = "Not an image",
            LocalPath = videoPath,
            CreatedAtUtc = DateTime.UtcNow
        });
        await dbContext.SaveChangesAsync();

        var controller = CreateController(dbContext);

        var assetId = await dbContext.MaterialAssets.Select(a => a.Id).SingleAsync();
        var result = await controller.MaterialImage(taskItem.Id, assetId, CancellationToken.None);

        Assert.IsAssignableFrom<BadRequestResult>(result);
    }

    private static TasksController CreateController(AppDbContext dbContext)
    {
        return new TasksController(
            new StubTaskService(),
            new StubFetchJobRunner(),
            new FakeFileStorageService(),
            dbContext,
            Microsoft.Extensions.Options.Options.Create(new StorageOptions { RootPath = "storage" }),
            NullLogger<TasksController>.Instance);
    }

    internal sealed class StubTaskService : ITaskService
    {
        public Task<IReadOnlyList<TaskListItemVm>> GetAllAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<TaskListItemVm>>([]);

        public Task<TaskDetailsVm?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
            => Task.FromResult<TaskDetailsVm?>(null);

        public Task<Guid> CreateAsync(TaskCreateVm model, CancellationToken cancellationToken = default)
            => Task.FromResult(Guid.NewGuid());

        public Task<bool> GenerateSearchTermsAsync(Guid taskItemId, CancellationToken cancellationToken = default)
            => Task.FromResult(true);

        public Task<int> CleanupOrphanMaterialAssetsAsync(Guid taskItemId, CancellationToken cancellationToken = default)
            => Task.FromResult(0);

        public Task<bool> UpsertSearchQueryAsync(Guid taskItemId, SearchQueryEditVm model, CancellationToken cancellationToken = default)
            => Task.FromResult(true);

        public Task<bool> DeleteSearchQueryAsync(Guid taskItemId, Guid searchQueryId, CancellationToken cancellationToken = default)
            => Task.FromResult(true);

        public Task<bool> SearchMaterialsAsync(Guid taskItemId, IReadOnlyCollection<string> providerNames, CancellationToken cancellationToken = default)
            => Task.FromResult(true);

        public Task<IReadOnlyList<ProviderMaterialCountVm>> GetProviderMaterialCountsAsync(Guid taskItemId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<ProviderMaterialCountVm>>([]);

        public Task<bool> UpdateMaterialReviewStatusAsync(Guid taskItemId, Guid materialAssetId, MaterialReviewStatus reviewStatus, CancellationToken cancellationToken = default)
            => Task.FromResult(true);

        public Task<ContentHashBackfillResult> BackfillContentHashesAsync(Guid taskItemId, CancellationToken cancellationToken = default)
            => Task.FromResult(new ContentHashBackfillResult(0, 0));
    }

    internal sealed class StubFetchJobRunner : IFetchJobRunner
    {
        public Task<FetchJob> EnqueueAsync(Guid taskItemId, string kind, object? payload, CancellationToken cancellationToken = default)
            => Task.FromResult(new FetchJob { Id = Guid.NewGuid(), TaskItemId = taskItemId, Kind = kind });

        public Task<int> RunPendingAsync(bool recoverRunningJobs = false, CancellationToken cancellationToken = default)
            => Task.FromResult(0);

        public Task ExecuteJobByIdAsync(Guid jobId, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }
}
