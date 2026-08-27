using Microsoft.Extensions.Logging;

namespace MaterialFinderStudio.Providers.Tts;

/// <summary>
/// Pure C# MP3 duration measurement (no ffmpeg). Parses MPEG audio frame headers
/// and computes total duration as frames * samplesPerFrame / sampleRate.
/// Handles CBR via a first-frame fast path and VBR by scanning all frames.
/// Returns null when the data is not parseable MP3 — never guesses.
/// </summary>
public static class Mp3DurationReader
{
    public static double? GetDurationSeconds(string filePath, ILogger? logger = null)
    {
        byte[] data;
        try
        {
            data = File.ReadAllBytes(filePath);
        }
        catch (IOException ex)
        {
            logger?.LogWarning(ex, "MP3 duration read failed for {FilePath}: file could not be read", filePath);
            return null;
        }

        if (!TryGetDurationSeconds(data, out var duration))
        {
            logger?.LogWarning(
                "MP3 duration read failed for {FilePath}: no valid MP3 frame sequence found ({ByteCount} bytes)",
                filePath,
                data.Length);
            return null;
        }

        return duration;
    }

    public static bool TryGetDurationSeconds(ReadOnlySpan<byte> data, out double durationSeconds)
    {
        durationSeconds = 0;

        var pos = SkipId3v2Tag(data);
        var start = FindFirstFrameSequence(data, pos);
        if (start < 0)
        {
            return false;
        }

        if (!TryParseFrameHeader(data.Slice(start), out var frame))
        {
            return false;
        }

        // CBR fast path: when the second frame repeats the first frame's bitrate,
        // every frame has the same length and the total is pure arithmetic.
        if (IsConstantBitrate(data, start, frame))
        {
            var audioLength = AudioDataLength(data, start);
            var frameCount = audioLength / frame.FrameLength;
            if (frameCount <= 0)
            {
                return false;
            }

            durationSeconds = frameCount * frame.SamplesPerFrame / (double)frame.SampleRateHz;
            return true;
        }

        // VBR (or uncertain): walk the frames one by one.
        long frames = 0;
        var cursor = start;
        while (cursor + 4 <= data.Length)
        {
            if (!TryParseFrameHeader(data.Slice(cursor), out var current) || current.FrameLength <= 0)
            {
                cursor++;
                continue;
            }

            frames++;
            cursor += current.FrameLength;
        }

        if (frames == 0)
        {
            return false;
        }

        durationSeconds = frames * frame.SamplesPerFrame / (double)frame.SampleRateHz;
        return true;
    }

    private static int SkipId3v2Tag(ReadOnlySpan<byte> data)
    {
        if (data.Length < 10 || data[0] != (byte)'I' || data[1] != (byte)'D' || data[2] != (byte)'3')
        {
            return 0;
        }

        // ID3v2 size is 4 syncsafe bytes (7 bits each) starting at offset 6.
        var size = ((data[6] & 0x7F) << 21) | ((data[7] & 0x7F) << 14) | ((data[8] & 0x7F) << 7) | (data[9] & 0x7F);
        return Math.Min(10 + size, data.Length);
    }

    /// <summary>
    /// Finds the offset of the first MP3 frame that is followed by another valid
    /// frame header. Requiring two consecutive valid frames filters out random
    /// bytes that happen to contain a sync word.
    /// </summary>
    private static int FindFirstFrameSequence(ReadOnlySpan<byte> data, int from)
    {
        for (var pos = from; pos + 4 <= data.Length; pos++)
        {
            if (data[pos] != 0xFF || (data[pos + 1] & 0xE0) != 0xE0)
            {
                continue;
            }

            if (!TryParseFrameHeader(data.Slice(pos), out var frame) || frame.FrameLength <= 0)
            {
                continue;
            }

            var next = pos + frame.FrameLength;
            if (next + 4 <= data.Length && TryParseFrameHeader(data.Slice(next), out _))
            {
                return pos;
            }
        }

        return -1;
    }

    private static bool IsConstantBitrate(ReadOnlySpan<byte> data, int start, in Mp3Frame first)
    {
        var secondPos = start + first.FrameLength;
        return secondPos + 4 <= data.Length
            && TryParseFrameHeader(data.Slice(secondPos), out var second)
            && second.BitrateKbps == first.BitrateKbps
            && second.SampleRateHz == first.SampleRateHz
            && second.Layer == first.Layer
            && second.Version == first.Version;
    }

    private static long AudioDataLength(ReadOnlySpan<byte> data, int start)
    {
        // A trailing ID3v1 tag (128 bytes starting with "TAG") is not audio.
        var end = data.Length;
        if (end - start > 128 && data[end - 128] == (byte)'T' && data[end - 127] == (byte)'A' && data[end - 126] == (byte)'G')
        {
            end -= 128;
        }

        return end - start;
    }

    private static bool TryParseFrameHeader(ReadOnlySpan<byte> data, out Mp3Frame frame)
    {
        frame = default;

        if (data.Length < 4 || data[0] != 0xFF || (data[1] & 0xE0) != 0xE0)
        {
            return false;
        }

        var versionBits = (data[1] >> 3) & 0x03;   // 00=MPEG2.5, 01=reserved, 10=MPEG2, 11=MPEG1
        var layerBits = (data[1] >> 1) & 0x03;     // 00=reserved, 01=Layer III, 10=Layer II, 11=Layer I

        if (versionBits == 0x01 || layerBits == 0x00)
        {
            return false;
        }

        var version = versionBits switch
        {
            0x03 => MpegVersion.Mpeg1,
            0x02 => MpegVersion.Mpeg2,
            _ => MpegVersion.Mpeg25
        };

        var layer = layerBits switch
        {
            0x03 => Mp3Layer.LayerI,
            0x02 => Mp3Layer.LayerII,
            _ => Mp3Layer.LayerIII
        };

        var bitrateIndex = (data[2] >> 4) & 0x0F;
        var sampleRateIndex = (data[2] >> 2) & 0x03;
        var padding = (data[2] >> 1) & 0x01;

        if (bitrateIndex == 0 || bitrateIndex == 0x0F || sampleRateIndex == 0x03)
        {
            // Free-format bitrate cannot be computed without side information;
            // reserved indices are invalid.
            return false;
        }

        var bitrateKbps = GetBitrateKbps(version, layer, bitrateIndex);
        var sampleRateHz = GetSampleRateHz(version, sampleRateIndex);
        if (bitrateKbps <= 0 || sampleRateHz <= 0)
        {
            return false;
        }

        var samplesPerFrame = GetSamplesPerFrame(version, layer);

        // Frame length in bytes: samplesPerFrame/8 * bitrate / sampleRate (+ padding slot).
        var frameLength = layer == Mp3Layer.LayerI
            ? (12 * bitrateKbps * 1000 / sampleRateHz + padding) * 4
            : samplesPerFrame / 8 * bitrateKbps * 1000 / sampleRateHz + padding;

        if (frameLength <= 4)
        {
            return false;
        }

        frame = new Mp3Frame(version, layer, bitrateKbps, sampleRateHz, samplesPerFrame, frameLength);
        return true;
    }

    private static int GetBitrateKbps(MpegVersion version, Mp3Layer layer, int index)
    {
        return (version, layer) switch
        {
            (MpegVersion.Mpeg1, Mp3Layer.LayerI) => index switch
            {
                1 => 32, 2 => 64, 3 => 96, 4 => 128, 5 => 160, 6 => 192, 7 => 224,
                8 => 256, 9 => 288, 10 => 320, 11 => 352, 12 => 384, 13 => 416, 14 => 448, _ => 0
            },
            (MpegVersion.Mpeg1, Mp3Layer.LayerII) => index switch
            {
                1 => 32, 2 => 48, 3 => 56, 4 => 64, 5 => 80, 6 => 96, 7 => 112,
                8 => 128, 9 => 160, 10 => 192, 11 => 224, 12 => 256, 13 => 320, 14 => 384, _ => 0
            },
            (MpegVersion.Mpeg1, Mp3Layer.LayerIII) => index switch
            {
                1 => 32, 2 => 40, 3 => 48, 4 => 56, 5 => 64, 6 => 80, 7 => 96,
                8 => 112, 9 => 128, 10 => 160, 11 => 192, 12 => 224, 13 => 256, 14 => 320, _ => 0
            },
            (MpegVersion.Mpeg2, Mp3Layer.LayerI) or (MpegVersion.Mpeg25, Mp3Layer.LayerI) => index switch
            {
                1 => 32, 2 => 48, 3 => 56, 4 => 64, 5 => 80, 6 => 96, 7 => 112,
                8 => 128, 9 => 144, 10 => 160, 11 => 176, 12 => 192, 13 => 224, 14 => 256, _ => 0
            },
            _ => index switch // MPEG2 / MPEG2.5 Layer II and III share one table
            {
                1 => 8, 2 => 16, 3 => 24, 4 => 32, 5 => 40, 6 => 48, 7 => 56,
                8 => 64, 9 => 80, 10 => 96, 11 => 112, 12 => 128, 13 => 144, 14 => 160, _ => 0
            }
        };
    }

    private static int GetSampleRateHz(MpegVersion version, int index)
    {
        return version switch
        {
            MpegVersion.Mpeg1 => index switch { 0 => 44100, 1 => 48000, 2 => 32000, _ => 0 },
            MpegVersion.Mpeg2 => index switch { 0 => 22050, 1 => 24000, 2 => 16000, _ => 0 },
            _ => index switch { 0 => 11025, 1 => 12000, 2 => 8000, _ => 0 }
        };
    }

    private static int GetSamplesPerFrame(MpegVersion version, Mp3Layer layer)
    {
        return layer switch
        {
            Mp3Layer.LayerI => 384,
            Mp3Layer.LayerII => 1152,
            _ => version == MpegVersion.Mpeg1 ? 1152 : 576 // Layer III
        };
    }

    private enum MpegVersion
    {
        Mpeg1,
        Mpeg2,
        Mpeg25
    }

    private enum Mp3Layer
    {
        LayerI,
        LayerII,
        LayerIII
    }

    private readonly record struct Mp3Frame(
        MpegVersion Version,
        Mp3Layer Layer,
        int BitrateKbps,
        int SampleRateHz,
        int SamplesPerFrame,
        int FrameLength);
}
