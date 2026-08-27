using System.Text.Json;
using MaterialFinderStudio.Configuration;
using MaterialFinderStudio.Data;
using MaterialFinderStudio.Models.Dtos;
using MaterialFinderStudio.Models.Entities;
using MaterialFinderStudio.Models.Enums;
using MaterialFinderStudio.Providers.Video;
using MaterialFinderStudio.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace MaterialFinderStudio.Tests;

public class VideoRenderServiceTests
{
    private static VideoRenderService CreateService(
        AppDbContext dbContext,
        IFfmpegRunner runner)
        => new(
            dbContext,
            new ScenarioMaterializer(
                dbContext,
                new FfmpegCommandPlanner(Microsoft.Extensions.Options.Options.Create(new RenderOptions())),
                Microsoft.Extensions.Options.Options.Create(new RenderOptions()),
                Microsoft.Extensions.Options.Options.Create(new MaterialFinderStudio.Configuration.ScenarioOptions()),
                NullLogger<ScenarioMaterializer>.Instance),
            runner,
            new FakeFileStorageService(),
            new AttributionBuilder(),
            NullLogger<VideoRenderService>.Instance);

    [Fact]
    public async Task NoScenarioFailsCleanly()
    {
        using var connection = TestSupport.CreateOpenSqliteConnection();
        await using var dbContext = TestSupport.CreateDbContext(connection);

        var taskItem = TestSupport.CreateTaskItem();
        dbContext.TaskItems.Add(taskItem);
        await dbContext.SaveChangesAsync();

        var service = CreateService(dbContext, new FakeFfmpegRunner());

        var result = await service.RenderAsync(taskItem.Id);

        Assert.False(result.Success);
        Assert.Contains("No Valid scenario", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        var row = await dbContext.VideoRenders.SingleAsync(r => r.TaskItemId == taskItem.Id);
        Assert.Equal(VideoRender.StatusFailed, row.Status);
        Assert.Contains("No Valid scenario", row.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task FailedRenderPersistsErrorRow()
    {
        using var connection = TestSupport.CreateOpenSqliteConnection();
        await using var dbContext = TestSupport.CreateDbContext(connection);

        var seeded = await SeedFullScenarioAsync(dbContext);

        // Runner stub that fails with a recognizable stderr tail.
        var failingRunner = new FakeFfmpegRunner(
            isAvailable: true,
            runResult: new FfmpegRunResult(false, 1, "STUB-RENDER-FAILURE broken input stream"));

        var service = CreateService(dbContext, failingRunner);

        var result = await service.RenderAsync(seeded.TaskItem.Id);

        Assert.False(result.Success);

        var row = await dbContext.VideoRenders.SingleAsync(r => r.TaskItemId == seeded.TaskItem.Id);
        Assert.Equal(VideoRender.StatusFailed, row.Status);
        Assert.Contains("STUB-RENDER-FAILURE", row.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(row.StartedAtUtc);
        Assert.NotNull(row.FinishedAtUtc);

        // The planned arguments were persisted for traceability.
        var arguments = JsonSerializer.Deserialize<List<string>>(row.FfmpegArgumentsJson);
        Assert.NotNull(arguments);
        Assert.NotEmpty(arguments!);
    }

    [Fact]
    public async Task MissingFfmpegFailsWithConfigHint()
    {
        using var connection = TestSupport.CreateOpenSqliteConnection();
        await using var dbContext = TestSupport.CreateDbContext(connection);

        var seeded = await SeedFullScenarioAsync(dbContext);

        var service = CreateService(dbContext, new FakeFfmpegRunner(isAvailable: false));

        var result = await service.RenderAsync(seeded.TaskItem.Id);

        Assert.False(result.Success);
        var row = await dbContext.VideoRenders.SingleAsync(r => r.TaskItemId == seeded.TaskItem.Id);
        Assert.Equal(VideoRender.StatusFailed, row.Status);
        Assert.Contains("Render:FfmpegPath", row.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Seeds a task with two synthesized segments, two downloaded assets and one
    /// Valid scenario binding them — the minimum needed to reach the ffmpeg run.
    /// </summary>
    private static async Task<(TaskItem TaskItem, VideoScenario Scenario)> SeedFullScenarioAsync(AppDbContext dbContext)
    {
        var taskItem = TestSupport.CreateTaskItem();

        var tempRoot = Path.Combine(Path.GetTempPath(), "mfs-tests-renderer", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);

        var imagePaths = new List<string>();
        var audioPaths = new List<string>();

        for (var i = 0; i < 2; i++)
        {
            var imagePath = Path.Combine(tempRoot, $"image-{i}.jpg");
            await File.WriteAllTextAsync(imagePath, "fake jpg bytes");
            imagePaths.Add(imagePath);

            var audioPath = Path.Combine(tempRoot, $"audio-{i}.mp3");
            await File.WriteAllTextAsync(audioPath, "fake mp3 bytes");
            audioPaths.Add(audioPath);
        }

        var scenarioScenes = new List<ScenarioSceneDto>();

        for (var i = 0; i < 2; i++)
        {
            var assetId = Guid.NewGuid();
            dbContext.VoiceoverSegments.Add(new VoiceoverSegment
            {
                Id = Guid.NewGuid(),
                TaskItemId = taskItem.Id,
                SceneNumber = i + 1,
                OrderIndex = i,
                Text = $"segment {i}",
                AudioFilePath = audioPaths[i],
                DurationSeconds = 1.5 + i,
                TtsProviderName = "openai",
                ModelName = "gpt-4o-mini-tts",
                VoiceName = "alloy",
                Status = VoiceoverSegment.StatusSynthesized,
                CreatedAtUtc = DateTime.UtcNow,
                UpdatedAtUtc = DateTime.UtcNow
            });

            dbContext.MaterialAssets.Add(new MaterialAsset
            {
                Id = assetId,
                TaskItemId = taskItem.Id,
                ProviderName = "wikimedia",
                AssetId = Guid.NewGuid().ToString("N"),
                Title = $"asset {i}",
                LocalPath = imagePaths[i],
                LicenseType = "CC BY-SA",
                AuthorName = "tester",
                SourceName = "Wikimedia Commons",
                SourceUrl = $"https://commons.wikimedia.org/wiki/File:test{i}.jpg",
                AttributionText = "Photo by tester / CC BY-SA / Wikimedia Commons",
                ReviewStatus = MaterialReviewStatus.Approved,
                CreatedAtUtc = DateTime.UtcNow
            });

            scenarioScenes.Add(new ScenarioSceneDto
            {
                SceneNumber = i + 1,
                VoiceoverSegmentOrderIndex = i,
                MaterialAssetId = assetId,
                Transition = "cut"
            });
        }

        var scenario = new VideoScenario
        {
            Id = Guid.NewGuid(),
            TaskItemId = taskItem.Id,
            Status = VideoScenario.StatusValid,
            JsonPayload = JsonSerializer.Serialize(new VideoScenarioDto { Scenes = scenarioScenes }),
            ModelName = "gpt-4o-mini",
            CreatedAtUtc = DateTime.UtcNow
        };

        dbContext.TaskItems.Add(taskItem);
        dbContext.VideoScenarios.Add(scenario);
        await dbContext.SaveChangesAsync();

        return (taskItem, scenario);
    }
}
