using MaterialFinderStudio.Configuration;
using MaterialFinderStudio.Models.Dtos;
using MaterialFinderStudio.Models.Entities;
using MaterialFinderStudio.Services;
using Microsoft.Extensions.Options;
using Xunit;

namespace MaterialFinderStudio.Tests;

/// <summary>
/// Multi-image-per-segment behaviour: deterministic scene timing, the ffmpeg
/// audio-trim chain and the textPart validation rules.
/// </summary>
public class ScenarioMultiSceneTests
{
    // ------------------------------------------------------------------ timer

    [Fact]
    public void EqualWeights_ProduceContiguousSlicesCoveringFullDuration()
    {
        var ok = ScenarioSceneTimer.TrySlice(30, new[] { 1d, 1d, 1d }, 2, out var slices, out var error);

        Assert.True(ok, error);
        Assert.Equal(3, slices.Count);
        Assert.Equal(0, slices[0].StartSeconds);
        Assert.Equal(30, slices[^1].EndSeconds);
        Assert.All(slices, slice => Assert.True(slice.DurationSeconds >= 2 - 0.001));
        for (var i = 1; i < slices.Count; i++)
        {
            Assert.Equal(slices[i - 1].EndSeconds, slices[i].StartSeconds);
        }
    }

    [Fact]
    public void CharWeights_ProportionalSlicesStillSumToDuration()
    {
        var ok = ScenarioSceneTimer.TrySlice(32.616, new[] { 100d, 50d, 50d }, 2, out var slices, out var error);

        Assert.True(ok, error);
        Assert.Equal(32.616, slices[^1].EndSeconds, precision: 3);
        Assert.InRange(slices[0].DurationSeconds, 32.616 / 2 - 0.01, 32.616 / 2 + 0.01);
    }

    [Fact]
    public void TinySlice_IsRaisedToMinimum_ByTakingFromLongestSlice()
    {
        // Weights 10 : 1 : 1 over 12 s → ~8.57 / 0.86 / 0.86 without enforcement.
        var ok = ScenarioSceneTimer.TrySlice(12, new[] { 10d, 1d, 1d }, 2, out var slices, out var error);

        Assert.True(ok, error);
        Assert.All(slices, slice => Assert.True(slice.DurationSeconds >= 2 - 0.001, $"{slice} below minimum"));
        Assert.Equal(12, slices[^1].EndSeconds, precision: 3);
    }

    [Fact]
    public void MinimumsThatCannotFit_FailWithClearError()
    {
        var ok = ScenarioSceneTimer.TrySlice(3, new[] { 1d, 1d, 1d }, 2, out _, out var error);

        Assert.False(ok);
        Assert.Contains("MinSceneDurationSeconds", error);
    }

    [Fact]
    public void AllNonPositiveWeights_FallBackToEqualSplit()
    {
        var ok = ScenarioSceneTimer.TrySlice(9, new[] { 0d, 0d, 0d }, 2, out var slices, out var error);

        Assert.True(ok, error);
        Assert.All(slices, slice => Assert.Equal(3, slice.DurationSeconds, precision: 3));
    }

    // --------------------------------------------------------------- planner

    [Fact]
    public void EveryVideoChain_NormalizesSampleAspectRatioForConcat()
    {
        // concat requires identical SAR on all inputs; source JPEGs carry odd
        // non-square SARs (e.g. 5913:5912), so every chain must emit setsar=1.
        var planner = new FfmpegCommandPlanner(
            Microsoft.Extensions.Options.Options.Create(new RenderOptions { Fps = 30 }));

        var scenes = new[]
        {
            new PlannedScene(1, @"C:\imgs\a.jpg", @"C:\aud\a.mp3", 3.0, "cut"),
            new PlannedScene(2, @"C:\imgs\b.jpg", @"C:\aud\b.mp3", 3.0, "fade")
        };

        var plan = planner.Plan(scenes, @"C:\out\video.mp4");
        var graph = plan.Arguments[plan.Arguments.ToList().IndexOf("-filter_complex") + 1];

        var videoChains = graph.Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Where(part => part.Contains(":v]", StringComparison.Ordinal))
            .ToList();

        Assert.Equal(2, videoChains.Count);
        Assert.All(videoChains, chain => Assert.Contains("setsar=1,", chain));
    }

    [Fact]
    public void TrimmedScene_UsesAtrimChainAndAdjustedPadding()
    {
        var planner = new FfmpegCommandPlanner(
            Microsoft.Extensions.Options.Options.Create(new RenderOptions
            {
                Fps = 30,
                ScenePaddingSeconds = 0.4
            }));

        var scenes = new[]
        {
            new PlannedScene(1, @"C:\imgs\a.jpg", @"C:\aud\seg.mp3", 5.5, "cut", 0, 5.1),
            new PlannedScene(2, @"C:\imgs\b.jpg", @"C:\aud\seg.mp3", 5.6, "fade", 5.1, 10.2)
        };

        var plan = planner.Plan(scenes, @"C:\out\video.mp4");
        var graph = plan.Arguments[plan.Arguments.ToList().IndexOf("-filter_complex") + 1];

        var audioChains = graph.Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Where(part => part.Contains(":a]", StringComparison.Ordinal))
            .ToList();

        // Input indices: image = 2*i, audio = 2*i + 1 → audio inputs are 1 and 3.
        Assert.Contains(
            "[1:a]atrim=start=0.000:end=5.100,asetpts=PTS-STARTPTS,apad=pad_dur=0.400[a0]",
            audioChains);
        Assert.Contains(
            "[3:a]atrim=start=5.100:end=10.200,asetpts=PTS-STARTPTS,apad=pad_dur=0.500[a1]",
            audioChains);
    }

    [Fact]
    public void UntrimmedScene_KeepsLegacyWholeAudioBehaviour()
    {
        var planner = new FfmpegCommandPlanner(
            Microsoft.Extensions.Options.Options.Create(new RenderOptions { ScenePaddingSeconds = 0.4 }));
        var scenes = new[] { new PlannedScene(1, @"C:\imgs\a.jpg", @"C:\aud\a.mp3", 3.0, "cut") };

        var plan = planner.Plan(scenes, @"C:\out\video.mp4");
        var graph = plan.Arguments[plan.Arguments.ToList().IndexOf("-filter_complex") + 1];

        Assert.DoesNotContain("atrim", graph);
        Assert.Contains("apad=pad_dur=0.400[a0]", graph);
    }

    // ------------------------------------------------------------- validator

    private static VoiceoverSegment Segment(int orderIndex, string text)
        => new()
        {
            Id = Guid.NewGuid(),
            TaskItemId = Guid.NewGuid(),
            OrderIndex = orderIndex,
            SceneNumber = orderIndex,
            Text = text,
            Status = VoiceoverSegment.StatusSynthesized,
            DurationSeconds = 20,
            CreatedAtUtc = DateTime.UtcNow,
            UpdatedAtUtc = DateTime.UtcNow
        };

    private static MaterialAsset Asset(Guid id)
        => new()
        {
            Id = id,
            TaskItemId = Guid.NewGuid(),
            ProviderName = "pixabay",
            LocalPath = @"C:\imgs\x.jpg",
            CreatedAtUtc = DateTime.UtcNow
        };

    [Fact]
    public void MultipleScenesPerSegment_AreAccepted()
    {
        var segment = Segment(0, "First sentence here. Second sentence here.");
        var assetId = Guid.NewGuid();
        var scenario = new VideoScenarioDto
        {
            Scenes =
            [
                new ScenarioSceneDto { SceneNumber = 1, VoiceoverSegmentOrderIndex = 0, MaterialAssetId = assetId, TextPart = "First sentence here." },
                new ScenarioSceneDto { SceneNumber = 2, VoiceoverSegmentOrderIndex = 0, MaterialAssetId = assetId, TextPart = "Second sentence here." }
            ]
        };

        var errors = VideoScenarioValidator.Validate(scenario, [segment], [Asset(assetId)], _ => true);

        Assert.Empty(errors);
    }

    [Fact]
    public void TextPartsThatDoNotReconstructNarration_AreStillAcceptedByValidator()
    {
        // LLM quoting drift must not throw away good image bindings; timing
        // falls back to an equal split instead (see AreTextPartsUsable tests).
        var segment = Segment(0, "First sentence here. Second sentence here.");
        var assetId = Guid.NewGuid();
        var scenario = new VideoScenarioDto
        {
            Scenes =
            [
                new ScenarioSceneDto { SceneNumber = 1, VoiceoverSegmentOrderIndex = 0, MaterialAssetId = assetId, TextPart = "First sentence here." },
                new ScenarioSceneDto { SceneNumber = 2, VoiceoverSegmentOrderIndex = 0, MaterialAssetId = assetId, TextPart = "Paraphrased ending." }
            ]
        };

        var errors = VideoScenarioValidator.Validate(scenario, [segment], [Asset(assetId)], _ => true);

        Assert.Empty(errors);
    }

    [Fact]
    public void MixedTextPartPresence_IsAcceptedByValidator()
    {
        var segment = Segment(0, "One two three four five.");
        var assetId = Guid.NewGuid();
        var scenario = new VideoScenarioDto
        {
            Scenes =
            [
                new ScenarioSceneDto { SceneNumber = 1, VoiceoverSegmentOrderIndex = 0, MaterialAssetId = assetId, TextPart = "One two three" },
                new ScenarioSceneDto { SceneNumber = 2, VoiceoverSegmentOrderIndex = 0, MaterialAssetId = assetId }
            ]
        };

        var errors = VideoScenarioValidator.Validate(scenario, [segment], [Asset(assetId)], _ => true);

        Assert.Empty(errors);
    }

    [Fact]
    public void AreTextPartsUsable_TrueForVerbatimParts_EvenWithQuotesAndBoundaryWhitespace()
    {
        const string narration = "The red stylish Porsche car embodies the dream. Its design is artful.";

        var usable = ScenarioSceneTimer.AreTextPartsUsable(
            narration,
            ["\u201CThe red stylish Porsche car embodies the dream.\u201D", " Its design is artful."]);

        Assert.True(usable);
    }

    [Fact]
    public void AreTextPartsUsable_FalseForParaphrasedOrMissingParts()
    {
        const string narration = "First sentence here. Second sentence here.";

        Assert.False(ScenarioSceneTimer.AreTextPartsUsable(
            narration, ["First sentence here.", "Paraphrased ending."]));
        Assert.False(ScenarioSceneTimer.AreTextPartsUsable(
            narration, ["First sentence here.", null]));
        Assert.False(ScenarioSceneTimer.AreTextPartsUsable(
            narration, Array.Empty<string?>()));
    }

    // --------------------------------------------------------------- prompt

    [Fact]
    public void BuildPrompt_StatesRequiredSceneCountPerSegment()
    {
        var segment = Segment(0, "Narration text.");
        segment.DurationSeconds = 32.616;

        var prompt = ScenarioGenerationService.BuildPrompt([segment], [], targetSceneDurationSeconds: 5);

        Assert.Contains("requiredScenes=7", prompt); // ceil(32.616 / 5)
        Assert.Contains("durationSeconds=32.616", prompt);
        Assert.Contains("textPart", prompt);
        Assert.Contains("Narration text.", prompt);
    }

    [Fact]
    public void ComputeRequiredSceneCount_RoundsUpAndClampsToOne()
    {
        Assert.Equal(7, ScenarioGenerationService.ComputeRequiredSceneCount(32.616, 5));
        Assert.Equal(1, ScenarioGenerationService.ComputeRequiredSceneCount(4, 5));
        Assert.Equal(1, ScenarioGenerationService.ComputeRequiredSceneCount(0, 5));
    }
}
