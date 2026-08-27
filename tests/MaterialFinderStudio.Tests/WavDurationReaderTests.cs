using MaterialFinderStudio.Providers.Tts;
using Xunit;

namespace MaterialFinderStudio.Tests;

public class WavDurationReaderTests
{
    [Fact]
    public void ComputesDurationFromHeader()
    {
        // PCM 8000 Hz, mono, 8-bit => byte rate = 8000; data chunk of 16000 bytes
        // => exactly 2.0 seconds.
        var wav = BuildWav(sampleRateHz: 8000, channels: 1, bitsPerSample: 8, dataByteCount: 16000);

        Assert.True(WavDurationReader.TryGetDurationSeconds(wav, out var duration));
        Assert.Equal(2.0, duration, precision: 6);
    }

    [Fact]
    public void StreamingDataChunkSizeFallsBackToFileLength()
    {
        // Some encoders write 0xFFFFFFFF as the data size; the reader must fall
        // back to the remaining file length.
        var wav = BuildWav(sampleRateHz: 16000, channels: 1, bitsPerSample: 16, dataByteCount: 32000, streamingDataSize: true);

        Assert.True(WavDurationReader.TryGetDurationSeconds(wav, out var duration));
        Assert.Equal(1.0, duration, precision: 6);
    }

    [Fact]
    public void GarbageReturnsNull()
    {
        var random = new Random(42);
        var garbage = new byte[512];
        random.NextBytes(garbage);

        Assert.False(WavDurationReader.TryGetDurationSeconds(garbage, out _));
    }

    private static byte[] BuildWav(int sampleRateHz, int channels, int bitsPerSample, int dataByteCount, bool streamingDataSize = false)
    {
        var blockAlign = channels * bitsPerSample / 8;
        var byteRate = sampleRateHz * blockAlign;

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);

        writer.Write("RIFF"u8);
        var riffSize = 4 + (8 + 16) + (8 + dataByteCount);
        writer.Write(riffSize);
        writer.Write("WAVE"u8);

        // fmt chunk (PCM = 1)
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1);              // audio format: PCM
        writer.Write((short)channels);
        writer.Write(sampleRateHz);
        writer.Write(byteRate);
        writer.Write((short)blockAlign);
        writer.Write((short)bitsPerSample);

        // data chunk
        writer.Write("data"u8);
        writer.Write(streamingDataSize ? unchecked((int)0xFFFFFFFF) : dataByteCount);
        writer.Write(new byte[dataByteCount]);

        writer.Flush();
        return stream.ToArray();
    }
}
