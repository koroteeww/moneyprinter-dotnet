using MaterialFinderStudio.Controllers;
using MaterialFinderStudio.Providers.Storage;
using MaterialFinderStudio.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace MaterialFinderStudio.Tests;

public class VideoControllerTests
{
    [Theory]
    [InlineData("..%2f..%2fappsettings.json")]
    [InlineData("../../appsettings.json")]
    [InlineData("a\\b.mp4")]
    [InlineData("video/../../appsettings.json")]
    public void VideoDownloadRejectsPathTraversal(string fileName)
    {
        var controller = CreateController();

        var result = controller.Download(Guid.NewGuid(), fileName);

        Assert.IsAssignableFrom<BadRequestResult>(result);
    }

    [Theory]
    [InlineData("video.mp4.exe")]
    [InlineData("output.avi")]
    [InlineData("notes.txt")]
    public void VideoDownloadRejectsNonVideoExtensions(string fileName)
    {
        var controller = CreateController();

        var result = controller.Download(Guid.NewGuid(), fileName);

        Assert.IsAssignableFrom<BadRequestResult>(result);
    }

    [Fact]
    public void VideoFileRejectsPathTraversalToo()
    {
        var controller = CreateController();

        var result = controller.File(Guid.NewGuid(), "../secrets.txt");

        Assert.IsAssignableFrom<BadRequestResult>(result);
    }

    [Fact]
    public void VideoDownloadReturnsNotFoundForMissingButValidFileName()
    {
        var controller = CreateController();

        var result = controller.Download(Guid.NewGuid(), "legit-output.mp4");

        Assert.IsAssignableFrom<NotFoundResult>(result);
    }

    private static VideoController CreateController()
    {
        return new VideoController(
            new TasksControllerTests.StubFetchJobRunner(),
            new StubScenarioMaterializer(),
            new FakeFileStorageService(),
            NullLogger<VideoController>.Instance);
    }

    private sealed class StubScenarioMaterializer : IScenarioMaterializer
    {
        public Task<ScenarioMaterializationResult> BuildPlannedScenesAsync(Guid taskItemId, CancellationToken cancellationToken = default)
            => Task.FromResult(new ScenarioMaterializationResult(false, Array.Empty<PlannedScene>(), "stub"));

        public Task<FfmpegPlanResult> BuildPlanAsync(Guid taskItemId, string outputFilePath, CancellationToken cancellationToken = default)
            => Task.FromResult(new FfmpegPlanResult(false, null, "stub"));
    }
}
