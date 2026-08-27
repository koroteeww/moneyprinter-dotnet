using MaterialFinderStudio.Configuration;
using MaterialFinderStudio.Controllers;
using MaterialFinderStudio.Providers.Storage;
using MaterialFinderStudio.Providers.Tts;
using MaterialFinderStudio.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace MaterialFinderStudio.Tests;

public class VoiceoverControllerTests
{
    [Theory]
    [InlineData("..%2f..%2fappsettings.json")]
    [InlineData("../../appsettings.json")]
    [InlineData("a\\b.mp3")]
    [InlineData("audio/../../appsettings.json")]
    public void AudioRejectsPathTraversal(string fileName)
    {
        var controller = CreateController();

        var result = controller.Audio(Guid.NewGuid(), fileName);

        Assert.IsAssignableFrom<BadRequestResult>(result);
    }

    [Fact]
    public void AudioReturnsNotFoundForMissingButValidFileName()
    {
        var controller = CreateController();

        var result = controller.Audio(Guid.NewGuid(), "000_legit.mp3");

        Assert.IsAssignableFrom<NotFoundResult>(result);
    }

    private static VoiceoverController CreateController()
    {
        return new VoiceoverController(
            new TasksControllerTests.StubFetchJobRunner(),
            new StubVoiceoverGenerationService(),
            new StubTtsResolver(),
            new FakeFileStorageService(),
            Microsoft.Extensions.Options.Options.Create(new TtsOptions()),
            NullLogger<VoiceoverController>.Instance);
    }

    private sealed class StubVoiceoverGenerationService : IVoiceoverGenerationService
    {
        public Task<VoiceoverGenerationResult> GenerateAsync(Guid taskItemId, bool force = false, CancellationToken cancellationToken = default)
            => Task.FromResult(new VoiceoverGenerationResult(true, null, 0, 0, 0, 0));

        public Task<bool> ResetSegmentAsync(Guid taskItemId, Guid segmentId, CancellationToken cancellationToken = default)
            => Task.FromResult(true);
    }

    private sealed class StubTtsResolver : ITtsProviderResolver
    {
        public ITtsProvider? Resolve() => null;
    }
}
