using MaterialFinderStudio.Models.Dtos;
using MaterialFinderStudio.Models.Entities;
using MaterialFinderStudio.Models.Enums;
using MaterialFinderStudio.Services;
using Xunit;

namespace MaterialFinderStudio.Tests;

public class ScenarioValidationTests
{
    private static VoiceoverSegment Segment(int orderIndex) => new()
    {
        Id = Guid.NewGuid(),
        TaskItemId = Guid.NewGuid(),
        OrderIndex = orderIndex,
        SceneNumber = orderIndex + 1,
        Text = $"Segment {orderIndex}",
        Status = VoiceoverSegment.StatusSynthesized
    };

    private static MaterialAsset Asset(Guid taskItemId, string localPath, MaterialReviewStatus reviewStatus = MaterialReviewStatus.Approved) => new()
    {
        Id = Guid.NewGuid(),
        TaskItemId = taskItemId,
        ProviderName = "wikimedia",
        AssetId = "asset-1",
        Title = "A picture",
        LocalPath = localPath,
        ReviewStatus = reviewStatus,
        CreatedAtUtc = DateTime.UtcNow
    };

    private static VideoScenarioDto Scenario(params (int sceneNumber, int orderIndex, Guid assetId, string transition)[] scenes) => new()
    {
        Scenes = scenes.Select(scene => new ScenarioSceneDto
        {
            SceneNumber = scene.sceneNumber,
            VoiceoverSegmentOrderIndex = scene.orderIndex,
            MaterialAssetId = scene.assetId,
            Transition = scene.transition,
            Note = "note"
        }).ToList()
    };

    [Fact]
    public void AllSegmentsCoveredExactlyOnce_ValidPayloadPasses()
    {
        var segments = new[] { Segment(0), Segment(1), Segment(2) };
        var assets = new[]
        {
            Asset(segments[0].TaskItemId, @"c:\tmp\a.jpg"),
            Asset(segments[0].TaskItemId, @"c:\tmp\b.jpg"),
            Asset(segments[0].TaskItemId, @"c:\tmp\c.jpg")
        };
        var scenario = Scenario(
            (1, 0, assets[0].Id, "cut"),
            (2, 1, assets[1].Id, "fade"),
            (3, 2, assets[2].Id, "cut"));

        var errors = VideoScenarioValidator.Validate(
            scenario, segments, assets, assetId => true);

        Assert.Empty(errors);
    }

    [Fact]
    public void MultipleScenesPerSegment_AreAllowed_ButEverySegmentStillNeedsCoverage()
    {
        var segments = new[] { Segment(0), Segment(1) };
        var assets = new[] { Asset(segments[0].TaskItemId, @"c:\tmp\a.jpg") };
        var scenario = Scenario(
            (1, 0, assets[0].Id, "cut"),
            (2, 0, assets[0].Id, "cut"));

        var errors = VideoScenarioValidator.Validate(
            scenario, segments, assets, assetId => true);

        // Two scenes on one segment are fine now (multi-image per segment)...
        Assert.DoesNotContain(errors, error => error.Contains("covered", StringComparison.OrdinalIgnoreCase)
                                               && error.Contains("times", StringComparison.OrdinalIgnoreCase));
        // ...but a fully uncovered segment is still an error.
        Assert.Contains(errors, error => error.Contains("segment 1 is not covered", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void UnknownAssetIdRejected()
    {
        var segments = new[] { Segment(0) };
        var assets = new[] { Asset(segments[0].TaskItemId, @"c:\tmp\a.jpg") };
        var unknownId = Guid.NewGuid();
        var scenario = Scenario((1, 0, unknownId, "cut"));

        var errors = VideoScenarioValidator.Validate(
            scenario, segments, assets, assetId => true);

        Assert.Contains(errors, error => error.Contains(unknownId.ToString()) && error.Contains("does not belong"));
    }

    [Fact]
    public void AssetFromAnotherTaskRejected()
    {
        var taskA = Guid.NewGuid();
        var taskB = Guid.NewGuid();
        var segments = new[] { Segment(0) };
        segments[0].TaskItemId = taskA;

        // The asset belongs to another task and is therefore not in this task's asset list.
        var foreignAsset = Asset(taskB, @"c:\tmp\foreign.jpg");
        var ownAssets = new[] { Asset(taskA, @"c:\tmp\a.jpg") };
        var scenario = Scenario((1, 0, foreignAsset.Id, "cut"));

        var errors = VideoScenarioValidator.Validate(
            scenario, segments, ownAssets, assetId => true);

        Assert.Contains(errors, error => error.Contains(foreignAsset.Id.ToString()) && error.Contains("does not belong"));
    }

    [Fact]
    public void MissingFileOnDiskRejected()
    {
        var segments = new[] { Segment(0) };
        var assets = new[] { Asset(segments[0].TaskItemId, @"c:\definitely\not\here.jpg") };
        var scenario = Scenario((1, 0, assets[0].Id, "cut"));

        var errors = VideoScenarioValidator.Validate(
            scenario, segments, assets, assetId => false);

        Assert.Contains(errors, error => error.Contains("does not exist on disk"));
    }

    [Fact]
    public void InvalidTransitionRejected()
    {
        var segments = new[] { Segment(0) };
        var assets = new[] { Asset(segments[0].TaskItemId, @"c:\tmp\a.jpg") };
        var scenario = Scenario((1, 0, assets[0].Id, "wipe"));

        var errors = VideoScenarioValidator.Validate(
            scenario, segments, assets, assetId => true);

        Assert.Contains(errors, error => error.Contains("transition 'wipe' is not allowed", StringComparison.OrdinalIgnoreCase));
    }
}
