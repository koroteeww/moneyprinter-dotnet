using System.Text.Json;
using MaterialFinderStudio.Configuration;
using MaterialFinderStudio.Data;
using MaterialFinderStudio.Models.Dtos;
using MaterialFinderStudio.Models.Entities;
using MaterialFinderStudio.Models.Enums;
using MaterialFinderStudio.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace MaterialFinderStudio.Tests;

public class ScenarioMaterializerTests
{
    private static ScenarioMaterializer CreateMaterializer(AppDbContext dbContext, RenderOptions? options = null)
        => new(
            dbContext,
            new FfmpegCommandPlanner(Microsoft.Extensions.Options.Options.Create(options ?? new RenderOptions())),
            Microsoft.Extensions.Options.Options.Create(options ?? new RenderOptions()),
            Microsoft.Extensions.Options.Options.Create(new ScenarioOptions()),
            NullLogger<ScenarioMaterializer>.Instance);

    private static async Task<TaskItem> SeedTaskAsync(AppDbContext dbContext)
    {
        var taskItem = TestSupport.CreateTaskItem();
        dbContext.TaskItems.Add(taskItem);
        await dbContext.SaveChangesAsync();
        return taskItem;
    }

    private static VoiceoverSegment CreateSegment(Guid taskItemId, int orderIndex, double durationSeconds, string audioPath)
    {
        var now = DateTime.UtcNow;
        return new VoiceoverSegment
        {
            Id = Guid.NewGuid(),
            TaskItemId = taskItemId,
            SceneNumber = orderIndex + 1,
            OrderIndex = orderIndex,
            Text = $"segment {orderIndex}",
            AudioFilePath = audioPath,
            DurationSeconds = durationSeconds,
            TtsProviderName = "openai",
            ModelName = "gpt-4o-mini-tts",
            VoiceName = "alloy",
            Status = VoiceoverSegment.StatusSynthesized,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
    }

    private static MaterialAsset CreateAsset(Guid taskItemId, string localPath)
    {
        return new MaterialAsset
        {
            Id = Guid.NewGuid(),
            TaskItemId = taskItemId,
            ProviderName = "wikimedia",
            AssetId = Guid.NewGuid().ToString("N"),
            Title = "test asset",
            LocalPath = localPath,
            LicenseType = "CC BY-SA",
            AuthorName = "tester",
            SourceName = "Wikimedia Commons",
            SourceUrl = "https://commons.wikimedia.org/wiki/File:test.jpg",
            AttributionText = "Photo by tester / CC BY-SA / Wikimedia Commons",
            ReviewStatus = MaterialReviewStatus.Approved,
            CreatedAtUtc = DateTime.UtcNow
        };
    }

    private static VideoScenario CreateScenario(Guid taskItemId, IReadOnlyList<(int sceneNumber, int orderIndex, Guid assetId, string transition)> scenes)
        => new()
        {
            Id = Guid.NewGuid(),
            TaskItemId = taskItemId,
            Status = VideoScenario.StatusValid,
            JsonPayload = JsonSerializer.Serialize(new VideoScenarioDto
            {
                Scenes = scenes.Select(scene => new ScenarioSceneDto
                {
                    SceneNumber = scene.sceneNumber,
                    VoiceoverSegmentOrderIndex = scene.orderIndex,
                    MaterialAssetId = scene.assetId,
                    Transition = scene.transition
                }).ToList()
            }),
            ModelName = "gpt-4o-mini",
            CreatedAtUtc = DateTime.UtcNow
        };

    private sealed record SeededData(TaskItem TaskItem, List<string> ImagePaths, List<string> AudioPaths);

    private static async Task<SeededData> SeedFullScenarioAsync(AppDbContext dbContext)
    {
        var taskItem = await SeedTaskAsync(dbContext);

        // Real temp files so existence checks pass.
        var tempRoot = Path.Combine(Path.GetTempPath(), "mfs-tests-materializer", Guid.NewGuid().ToString("N"));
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

        var segment0 = CreateSegment(taskItem.Id, 0, 3.2, audioPaths[0]);
        var segment1 = CreateSegment(taskItem.Id, 1, 2.0, audioPaths[1]);
        var asset0 = CreateAsset(taskItem.Id, imagePaths[0]);
        var asset1 = CreateAsset(taskItem.Id, imagePaths[1]);

        dbContext.VoiceoverSegments.AddRange(segment0, segment1);
        dbContext.MaterialAssets.AddRange(asset0, asset1);
        dbContext.VideoScenarios.Add(CreateScenario(taskItem.Id,
        [
            (1, 0, asset0.Id, "cut"),
            (2, 1, asset1.Id, "fade")
        ]));
        await dbContext.SaveChangesAsync();

        return new SeededData(taskItem, imagePaths, audioPaths);
    }

    [Fact]
    public async Task BuildsPlannedScenesFromValidScenario()
    {
        using var connection = TestSupport.CreateOpenSqliteConnection();
        await using var dbContext = TestSupport.CreateDbContext(connection);

        var seed = await SeedFullScenarioAsync(dbContext);
        var materializer = CreateMaterializer(dbContext);

        var result = await materializer.BuildPlannedScenesAsync(seed.TaskItem.Id);

        Assert.True(result.Success, result.Error ?? "expected success");
        Assert.Equal(2, result.Scenes.Count);

        // Order follows SceneNumber; durations are segment duration + padding.
        Assert.Equal(1, result.Scenes[0].SceneNumber);
        Assert.Equal(seed.ImagePaths[0], result.Scenes[0].ImagePath);
        Assert.Equal(seed.AudioPaths[0], result.Scenes[0].AudioPath);
        Assert.Equal(3.6, result.Scenes[0].DurationSeconds, precision: 3);
        Assert.Equal("cut", result.Scenes[0].Transition);

        Assert.Equal(2, result.Scenes[1].SceneNumber);
        Assert.Equal(seed.ImagePaths[1], result.Scenes[1].ImagePath);
        Assert.Equal(2.4, result.Scenes[1].DurationSeconds, precision: 3);
        Assert.Equal("fade", result.Scenes[1].Transition);

        // The combined plan path also works end-to-end.
        var planResult = await materializer.BuildPlanAsync(
            seed.TaskItem.Id,
            Path.Combine(Path.GetTempPath(), "mfs-tests-materializer", "out.mp4"));
        Assert.True(planResult.Success, planResult.Error ?? "expected plan success");
        Assert.NotNull(planResult.Plan);
        Assert.Equal(6.0, planResult.Plan!.TotalDurationSeconds, precision: 3);
    }

    [Fact]
    public async Task MissingFileProducesAggregateErrorListingAllMissing()
    {
        using var connection = TestSupport.CreateOpenSqliteConnection();
        await using var dbContext = TestSupport.CreateDbContext(connection);

        var seed = await SeedFullScenarioAsync(dbContext);

        // Break BOTH a material file and an audio file — the error must list both.
        File.Delete(seed.ImagePaths[1]);
        File.Delete(seed.AudioPaths[0]);

        var materializer = CreateMaterializer(dbContext);
        var result = await materializer.BuildPlannedScenesAsync(seed.TaskItem.Id);

        Assert.False(result.Success);
        Assert.NotNull(result.Error);
        Assert.Contains(seed.ImagePaths[1], result.Error);
        Assert.Contains(seed.AudioPaths[0], result.Error);
        Assert.DoesNotContain(seed.ImagePaths[0], result.Error, StringComparison.OrdinalIgnoreCase);
    }
}
