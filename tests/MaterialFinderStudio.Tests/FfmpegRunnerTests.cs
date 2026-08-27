using MaterialFinderStudio.Configuration;
using MaterialFinderStudio.Providers.Video;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace MaterialFinderStudio.Tests;

public class FfmpegRunnerTests
{
    private static string TestDataPath(string fileName)
        => Path.Combine(AppContext.BaseDirectory, "TestData", fileName);

    private static FfmpegProcessRunner CreateRunner(RenderOptions? options = null)
        => new(
            Microsoft.Extensions.Options.Options.Create(options ?? new RenderOptions()),
            NullLogger<FfmpegProcessRunner>.Instance);

    [Fact]
    public void IsAvailableFalseForMissingBinary()
    {
        var missingPath = Path.Combine(Path.GetTempPath(), "mfs-tests", "no-such-ffmpeg-does-not-exist.exe");
        var runner = CreateRunner(new RenderOptions { FfmpegPath = missingPath });

        Assert.False(runner.IsAvailable());
        Assert.Null(runner.VersionString);
    }

    [Fact]
    public async Task CapturesStderrTailOnFailure()
    {
        // .cmd stubs only exist on Windows; the CI/dev environment here is Windows.
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var runner = CreateRunner(new RenderOptions { FfmpegPath = TestDataPath("ffmpeg-fail.cmd") });

        var result = await runner.RunAsync(["-version"], onOutput: null, ct: CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("STUB-ERROR-TEXT", result.StdErrorTail);
    }

    [Fact]
    public async Task CancellationKillsProcess()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var runner = CreateRunner(new RenderOptions
        {
            FfmpegPath = TestDataPath("ffmpeg-slow.cmd"),
            TimeoutMinutes = 5
        });

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        var startedAt = DateTime.UtcNow;

        var result = await runner.RunAsync(["-loop", "1"], onOutput: null, cts.Token);

        var elapsed = DateTime.UtcNow - startedAt;

        Assert.False(result.IsSuccess);
        Assert.True(elapsed < TimeSpan.FromSeconds(15), $"Run took {elapsed}; cancellation did not kill the process promptly.");
    }
}
