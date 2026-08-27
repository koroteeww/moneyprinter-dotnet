using System.Text.Json;
using MaterialFinderStudio.Configuration;
using MaterialFinderStudio.Data;
using MaterialFinderStudio.Models.Dtos;
using MaterialFinderStudio.Models.Entities;
using MaterialFinderStudio.Models.Enums;
using MaterialFinderStudio.Providers.Llm;
using MaterialFinderStudio.Providers.Storage;
using MaterialFinderStudio.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace MaterialFinderStudio.Tests;

public class ScenarioGenerationServiceTests
{
    [Fact]
    public async Task LlmGarbageIsReportedNotSavedAsValid()
    {
        using var connection = TestSupport.CreateOpenSqliteConnection();
        await using var dbContext = TestSupport.CreateDbContext(connection);
        await using var observerContext = TestSupport.CreateDbContext(connection);

        var seed = await SeedTaskWithVoiceoverAndMaterialsAsync(dbContext);
        var fileStorage = new FakeFileStorageService();
        var llmClient = new FakeLlmClient("This is not JSON at all, sorry.");
        var service = CreateService(dbContext, fileStorage, llmClient);

        var result = await service.GenerateAsync(seed.TaskItem.Id);

        Assert.False(result.Success);
        Assert.NotNull(result.ValidationErrors);

        var scenarioRow = await observerContext.VideoScenarios
            .AsNoTracking()
            .SingleAsync(scenario => scenario.TaskItemId == seed.TaskItem.Id);

        Assert.Equal(VideoScenario.StatusInvalid, scenarioRow.Status);
        Assert.False(string.IsNullOrWhiteSpace(scenarioRow.ValidationErrors));

        // Artifact must NOT be written for invalid scenarios.
        var artifactPath = Path.Combine(fileStorage.GetTaskRootPath(seed.TaskItem.Id), "artifacts", "scenario.json");
        Assert.False(File.Exists(artifactPath), $"Invalid scenario must not produce '{artifactPath}'");
    }

    [Fact]
    public async Task ValidJsonBecomesValidScenario()
    {
        using var connection = TestSupport.CreateOpenSqliteConnection();
        await using var dbContext = TestSupport.CreateDbContext(connection);
        await using var observerContext = TestSupport.CreateDbContext(connection);

        var seed = await SeedTaskWithVoiceoverAndMaterialsAsync(dbContext);
        var fileStorage = new FakeFileStorageService();

        var payload = JsonSerializer.Serialize(new VideoScenarioDto
        {
            Scenes =
            [
                new ScenarioSceneDto { SceneNumber = 1, VoiceoverSegmentOrderIndex = 0, MaterialAssetId = seed.Assets[0].Id, Transition = "cut", Note = "opening" },
                new ScenarioSceneDto { SceneNumber = 2, VoiceoverSegmentOrderIndex = 1, MaterialAssetId = seed.Assets[1].Id, Transition = "fade", Note = "closing" }
            ]
        });

        var llmClient = new FakeLlmClient($"Here is the scenario:\n{payload}");
        var service = CreateService(dbContext, fileStorage, llmClient);

        var result = await service.GenerateAsync(seed.TaskItem.Id);

        Assert.True(result.Success, result.ErrorMessage ?? "expected success");
        Assert.Equal(2, result.SceneCount);

        var scenarioRow = await observerContext.VideoScenarios
            .AsNoTracking()
            .SingleAsync(scenario => scenario.TaskItemId == seed.TaskItem.Id);

        Assert.Equal(VideoScenario.StatusValid, scenarioRow.Status);
        Assert.Null(scenarioRow.ValidationErrors);
        Assert.Equal(FakeLlmClient.ModelName, scenarioRow.ModelName);

        // Artifact written and parseable.
        var artifactPath = Path.Combine(fileStorage.GetTaskRootPath(seed.TaskItem.Id), "artifacts", "scenario.json");
        Assert.True(File.Exists(artifactPath), $"Expected artifact at '{artifactPath}'");
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(artifactPath));
        Assert.Equal(2, document.RootElement.GetProperty("scenes").GetArrayLength());
    }

    [Fact]
    public async Task MissingVoiceoverFailsCleanly()
    {
        using var connection = TestSupport.CreateOpenSqliteConnection();
        await using var dbContext = TestSupport.CreateDbContext(connection);

        var taskItem = TestSupport.CreateTaskItem();
        dbContext.TaskItems.Add(taskItem);
        await dbContext.SaveChangesAsync();

        var service = CreateService(dbContext, new FakeFileStorageService(), new FakeLlmClient("{}"));

        var result = await service.GenerateAsync(taskItem.Id);

        Assert.False(result.Success);
        Assert.Contains("voiceover", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, await dbContext.VideoScenarios.CountAsync(scenario => scenario.TaskItemId == taskItem.Id));
    }

    private static ScenarioGenerationService CreateService(
        AppDbContext dbContext,
        FakeFileStorageService fileStorage,
        FakeLlmClient llmClient)
    {
        return new ScenarioGenerationService(
            dbContext,
            llmClient,
            new FakeLlmPromptLogWriter(),
            fileStorage,
            Microsoft.Extensions.Options.Options.Create(new OpenAiOptions { DefaultModel = "gpt-4o-mini" }),
            Microsoft.Extensions.Options.Options.Create(new MaterialFinderStudio.Configuration.ScenarioOptions()),
            NullLogger<ScenarioGenerationService>.Instance);
    }

    private static async Task<(TaskItem TaskItem, List<MaterialAsset> Assets)> SeedTaskWithVoiceoverAndMaterialsAsync(
        AppDbContext dbContext)
    {
        var now = DateTime.UtcNow;
        var taskItem = TestSupport.CreateTaskItem();
        dbContext.TaskItems.Add(taskItem);

        dbContext.ScriptDrafts.Add(new ScriptDraft
        {
            Id = Guid.NewGuid(),
            TaskItemId = taskItem.Id,
            Version = 1,
            Title = "Script v1",
            Content = "Paragraph one.\n\nParagraph two.",
            CreatedAtUtc = now
        });

        for (var orderIndex = 0; orderIndex < 2; orderIndex++)
        {
            dbContext.VoiceoverSegments.Add(new VoiceoverSegment
            {
                Id = Guid.NewGuid(),
                TaskItemId = taskItem.Id,
                SceneNumber = orderIndex + 1,
                OrderIndex = orderIndex,
                Text = $"Segment text {orderIndex}",
                Status = VoiceoverSegment.StatusSynthesized,
                DurationSeconds = 3.5,
                VoiceName = "alloy",
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            });
        }

        var assets = new List<MaterialAsset>();
        var materialsDirectory = Path.Combine(Path.GetTempPath(), "mfs-tests", "scenario-seed", "materials");
        Directory.CreateDirectory(materialsDirectory);
        for (var index = 0; index < 2; index++)
        {
            var localPath = Path.Combine(materialsDirectory, $"{taskItem.Id:N}-asset-{index}.jpg");
            await File.WriteAllTextAsync(localPath, "image-bytes");

            var asset = new MaterialAsset
            {
                Id = Guid.NewGuid(),
                TaskItemId = taskItem.Id,
                ProviderName = "wikimedia",
                AssetId = $"asset-{index}",
                Title = $"Picture {index}",
                AuthorName = "Author",
                LicenseType = "CC BY-SA",
                AttributionText = "Author / CC BY-SA",
                LocalPath = localPath,
                ReviewStatus = index == 0 ? MaterialReviewStatus.Approved : MaterialReviewStatus.New,
                CreatedAtUtc = now
            };
            assets.Add(asset);
            dbContext.MaterialAssets.Add(asset);
        }

        await dbContext.SaveChangesAsync();
        return (taskItem, assets);
    }
}

public sealed class FakeLlmClient : ILlmClient
{
    public const string ModelName = "fake-scenario-model";

    private readonly string _responseText;

    public FakeLlmClient(string responseText)
    {
        _responseText = responseText;
    }

    public Task<LlmResponse> ExecutePromptAsync(LlmPromptRequest request, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(new LlmResponse(true, _responseText, ModelName, null));
    }
}
