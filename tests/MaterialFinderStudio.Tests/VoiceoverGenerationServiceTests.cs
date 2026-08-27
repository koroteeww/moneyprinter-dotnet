using System.Text.Json;
using MaterialFinderStudio.Configuration;
using MaterialFinderStudio.Data;
using MaterialFinderStudio.Models.Entities;
using MaterialFinderStudio.Providers.Storage;
using MaterialFinderStudio.Providers.Tts;
using MaterialFinderStudio.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace MaterialFinderStudio.Tests;

public class VoiceoverGenerationServiceTests
{
    [Fact]
    public async Task NoScriptFailsCleanly()
    {
        using var connection = TestSupport.CreateOpenSqliteConnection();
        await using var dbContext = TestSupport.CreateDbContext(connection);

        var taskItem = TestSupport.CreateTaskItem();
        dbContext.TaskItems.Add(taskItem);
        await dbContext.SaveChangesAsync();

        var provider = new FakeTtsProvider();
        var service = CreateService(dbContext, new StubTtsResolver(provider));

        var result = await service.GenerateAsync(taskItem.Id);

        Assert.False(result.Success);
        Assert.Equal(0, result.SynthesizedCount);
        Assert.Equal(0, await dbContext.VoiceoverSegments.CountAsync(s => s.TaskItemId == taskItem.Id));
        Assert.Equal(0, provider.CallCount);
    }

    [Fact]
    public async Task NoTtsProviderFailsJobWithClearError()
    {
        using var connection = TestSupport.CreateOpenSqliteConnection();
        await using var dbContext = TestSupport.CreateDbContext(connection);

        var taskItem = await SeedTaskWithScriptAsync(dbContext);
        var service = CreateService(dbContext, new StubTtsResolver(null));

        var result = await service.GenerateAsync(taskItem.Id);

        Assert.False(result.Success);
        Assert.Contains("No TTS provider configured", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("configuration", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SynthesizesEachSegmentAndPersistsImmediately()
    {
        using var connection = TestSupport.CreateOpenSqliteConnection();
        await using var dbContext = TestSupport.CreateDbContext(connection);
        await using var observerContext = TestSupport.CreateDbContext(connection);

        var taskItem = await SeedTaskWithScriptAsync(dbContext, paragraphCount: 3);
        var fileStorage = new FakeFileStorageService();
        var promptLogWriter = new FakeLlmPromptLogWriter();
        var provider = new FakeTtsProvider();
        var service = CreateService(dbContext, new StubTtsResolver(provider), fileStorage, promptLogWriter);

        var result = await service.GenerateAsync(taskItem.Id);

        Assert.True(result.Success);
        Assert.Equal(3, result.SynthesizedCount);
        Assert.Equal(0, result.FailedCount);
        Assert.Equal(4.5, result.TotalDurationSeconds, precision: 6);

        var segments = await observerContext.VoiceoverSegments
            .AsNoTracking()
            .Where(s => s.TaskItemId == taskItem.Id)
            .OrderBy(s => s.OrderIndex)
            .ToListAsync();

        Assert.Equal(3, segments.Count);
        foreach (var segment in segments)
        {
            Assert.Equal(VoiceoverSegment.StatusSynthesized, segment.Status);
            Assert.Equal(1.5, segment.DurationSeconds);
            Assert.Equal("FakeTts", segment.TtsProviderName);
            Assert.Equal("fake-tts-model", segment.ModelName);
            Assert.NotNull(segment.AudioFilePath);
            Assert.True(File.Exists(segment.AudioFilePath), $"Expected audio at '{segment.AudioFilePath}'");
        }

        // Artifact written and parseable.
        var artifactPath = Path.Combine(fileStorage.GetTaskRootPath(taskItem.Id), "artifacts", "voiceover.json");
        Assert.True(File.Exists(artifactPath), $"Expected artifact at '{artifactPath}'");
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(artifactPath));
        Assert.Equal(3, document.RootElement.GetProperty("segments").GetArrayLength());
        Assert.Equal(4.5, document.RootElement.GetProperty("totalDurationSeconds").GetDouble(), precision: 6);

        // One prompt log per synthesis attempt.
        Assert.Equal(3, promptLogWriter.Written.Count);
        Assert.All(promptLogWriter.Written, log =>
        {
            Assert.Equal("tts.synthesize", log.OperationName);
            Assert.True(log.IsSuccess);
        });
    }

    [Fact]
    public async Task FailedSegmentDoesNotAbortOthers()
    {
        using var connection = TestSupport.CreateOpenSqliteConnection();
        await using var dbContext = TestSupport.CreateDbContext(connection);

        var taskItem = await SeedTaskWithScriptAsync(dbContext, paragraphCount: 3);
        var provider = new FakeTtsProvider();
        provider.FailOrderIndexes.Add(1); // second segment (order indexes are 0-based)

        var service = CreateService(dbContext, new StubTtsResolver(provider));

        var result = await service.GenerateAsync(taskItem.Id);

        Assert.True(result.Success);
        Assert.Equal(2, result.SynthesizedCount);
        Assert.Equal(1, result.FailedCount);

        var segments = await dbContext.VoiceoverSegments
            .AsNoTracking()
            .Where(s => s.TaskItemId == taskItem.Id)
            .ToDictionaryAsync(s => s.OrderIndex);

        Assert.Equal(VoiceoverSegment.StatusFailed, segments[1].Status);
        Assert.Contains("Simulated TTS failure", segments[1].ErrorMessage);
        Assert.Equal(VoiceoverSegment.StatusSynthesized, segments[0].Status);
        Assert.Equal(VoiceoverSegment.StatusSynthesized, segments[2].Status);
    }

    [Fact]
    public async Task ResumableSkipsUnchangedSegments()
    {
        using var connection = TestSupport.CreateOpenSqliteConnection();
        await using var dbContext = TestSupport.CreateDbContext(connection);

        var taskItem = await SeedTaskWithScriptAsync(dbContext, paragraphCount: 3);

        var failingProvider = new FakeTtsProvider();
        failingProvider.FailOrderIndexes.Add(2);
        var firstRun = await CreateService(dbContext, new StubTtsResolver(failingProvider)).GenerateAsync(taskItem.Id);
        Assert.True(firstRun.Success);
        Assert.Equal(1, firstRun.FailedCount);

        // Second run: only the previously failed segment is synthesized again.
        var retryProvider = new FakeTtsProvider();
        var secondRun = await CreateService(dbContext, new StubTtsResolver(retryProvider)).GenerateAsync(taskItem.Id);

        Assert.True(secondRun.Success);
        Assert.Equal(1, secondRun.SynthesizedCount);
        Assert.Equal(2, secondRun.SkippedCount);
        Assert.Equal(1, retryProvider.CallCount);

        var allSynthesized = await dbContext.VoiceoverSegments
            .AsNoTracking()
            .Where(s => s.TaskItemId == taskItem.Id)
            .ToListAsync();
        Assert.All(allSynthesized, s => Assert.Equal(VoiceoverSegment.StatusSynthesized, s.Status));
    }

    private static VoiceoverGenerationService CreateService(
        AppDbContext dbContext,
        ITtsProviderResolver resolver,
        IFileStorageService? fileStorage = null,
        FakeLlmPromptLogWriter? promptLogWriter = null)
    {
        return new VoiceoverGenerationService(
            dbContext,
            resolver,
            new ScriptSegmenter(),
            fileStorage ?? new FakeFileStorageService(),
            promptLogWriter ?? new FakeLlmPromptLogWriter(),
            Microsoft.Extensions.Options.Options.Create(new TtsOptions { Provider = "FakeTts", Voice = "alloy", MaxCharactersPerSegment = 4000, MinCharactersPerSegment = 200 }),
            NullLogger<VoiceoverGenerationService>.Instance);
    }

    /// <summary>Seeds a task with a script draft whose paragraphs are long enough to stay unmerged.</summary>
    private static async Task<TaskItem> SeedTaskWithScriptAsync(AppDbContext dbContext, int paragraphCount = 2)
    {
        var taskItem = TestSupport.CreateTaskItem();

        var paragraph = new string('a', 240);
        var content = string.Join("\n\n", Enumerable.Repeat(paragraph, paragraphCount));

        taskItem.ScriptDrafts.Add(new ScriptDraft
        {
            Id = Guid.NewGuid(),
            TaskItemId = taskItem.Id,
            Version = 1,
            Title = "Test script",
            Content = content,
            CreatedAtUtc = DateTime.UtcNow,
            UpdatedAtUtc = DateTime.UtcNow
        });

        dbContext.TaskItems.Add(taskItem);
        await dbContext.SaveChangesAsync();
        return taskItem;
    }

    private sealed class StubTtsResolver(ITtsProvider? provider) : ITtsProviderResolver
    {
        public ITtsProvider? Resolve() => provider;
    }

    /// <summary>
    /// Writes a small valid CBR MP3 payload to the requested output path and
    /// reports a fixed measured duration, mimicking the real providers.
    /// </summary>
    private sealed class FakeTtsProvider : ITtsProvider
    {
        public const string ProviderNameConst = "FakeTts";

        public string ProviderName => ProviderNameConst;

        public int CallCount;

        public readonly HashSet<int> FailOrderIndexes = new();

        public Task<TtsResult> SynthesizeAsync(TtsRequest request, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref CallCount);

            var fileName = Path.GetFileName(request.OutputFilePath);
            var orderIndex = int.Parse(fileName.AsSpan(0, 3));

            if (FailOrderIndexes.Contains(orderIndex))
            {
                return Task.FromResult(new TtsResult(false, null, null, null, "Simulated TTS failure"));
            }

            Directory.CreateDirectory(Path.GetDirectoryName(request.OutputFilePath)!);
            File.WriteAllBytes(request.OutputFilePath, CreateTinyMp3());

            return Task.FromResult(new TtsResult(true, request.OutputFilePath, 1.5, "fake-tts-model", null));
        }

        private static byte[] CreateTinyMp3()
        {
            // MPEG-1 Layer III, 128 kbps, 44.1 kHz -> 417-byte frames (0xFF 0xFB 0x90 0x00).
            var frameLength = 417;
            var frameCount = 10;
            var data = new byte[frameLength * frameCount];
            for (var i = 0; i < frameCount; i++)
            {
                var offset = i * frameLength;
                data[offset] = 0xFF;
                data[offset + 1] = 0xFB;
                data[offset + 2] = 0x90;
                data[offset + 3] = 0x00;
            }

            return data;
        }
    }
}
