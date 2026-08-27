using MaterialFinderStudio.Providers.Tts;
using Xunit;

namespace MaterialFinderStudio.Tests;

public class Mp3DurationReaderTests
{
    // Fixture: ffmpeg-generated CBR MP3 (44100 Hz mono, 64 kbps, no Xing header),
    // exactly 78 Layer III frames => 78 * 1152 / 44100 = 2.0375 s.
    private const string CbrFixtureFileName = "TestData/cbr-sample.mp3";
    private const double CbrFixtureExpectedSeconds = 2.0375;

    [Fact]
    public void KnownCbrFileReturnsExactDuration()
    {
        var filePath = Path.Combine(AppContext.BaseDirectory, CbrFixtureFileName);
        Assert.True(File.Exists(filePath), $"Test fixture missing: {filePath}");

        var duration = Mp3DurationReader.GetDurationSeconds(filePath);

        Assert.NotNull(duration);
        Assert.InRange(duration.Value, CbrFixtureExpectedSeconds - 0.1, CbrFixtureExpectedSeconds + 0.1);
    }

    [Fact]
    public void GarbageFileReturnsNull()
    {
        var filePath = CreateTempFile("garbage.mp3", data =>
        {
            var random = new Random(12345);
            random.NextBytes(data);
        });

        try
        {
            var duration = Mp3DurationReader.GetDurationSeconds(filePath);

            Assert.Null(duration);
        }
        finally
        {
            File.Delete(filePath);
        }
    }

    [Fact]
    public void EmptyFileReturnsNull()
    {
        var filePath = CreateTempFile("empty.mp3", _ => { });

        try
        {
            var duration = Mp3DurationReader.GetDurationSeconds(filePath);

            Assert.Null(duration);
        }
        finally
        {
            File.Delete(filePath);
        }
    }

    private static string CreateTempFile(string fileName, Action<byte[]> fill)
    {
        var filePath = Path.Combine(Path.GetTempPath(), $"mp3-duration-{Guid.NewGuid():N}-{fileName}");
        var data = new byte[2048];
        fill(data);
        File.WriteAllBytes(filePath, data);
        return filePath;
    }
}
