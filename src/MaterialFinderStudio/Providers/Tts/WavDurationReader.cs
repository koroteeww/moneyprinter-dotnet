using Microsoft.Extensions.Logging;

namespace MaterialFinderStudio.Providers.Tts;

/// <summary>
/// Pure C# WAV (RIFF) duration measurement (no ffmpeg). Walks the chunk list,
/// reads the byte rate from the "fmt " chunk and the audio size from the "data"
/// chunk. Returns null when the file is not a parseable WAV — never guesses.
/// </summary>
public static class WavDurationReader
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
            logger?.LogWarning(ex, "WAV duration read failed for {FilePath}: file could not be read", filePath);
            return null;
        }

        if (!TryGetDurationSeconds(data, out var duration))
        {
            logger?.LogWarning(
                "WAV duration read failed for {FilePath}: no valid RIFF/WAVE structure found ({ByteCount} bytes)",
                filePath,
                data.Length);
            return null;
        }

        return duration;
    }

    public static bool TryGetDurationSeconds(ReadOnlySpan<byte> data, out double durationSeconds)
    {
        durationSeconds = 0;

        // RIFF header: "RIFF" + fileSize(4) + "WAVE"
        if (data.Length < 12
            || data[0] != (byte)'R' || data[1] != (byte)'I' || data[2] != (byte)'F' || data[3] != (byte)'F'
            || data[8] != (byte)'W' || data[9] != (byte)'A' || data[10] != (byte)'V' || data[11] != (byte)'E')
        {
            return false;
        }

        long? byteRate = null;
        var dataSize = -1L;
        var pos = 12;

        while (pos + 8 <= data.Length)
        {
            var chunkId = System.Text.Encoding.ASCII.GetString(data.Slice(pos, 4));
            var chunkSize = BitConverter.ToUInt32(data.Slice(pos + 4, 4));

            if (chunkId == "fmt ")
            {
                if (pos + 8 + 16 > data.Length)
                {
                    return false;
                }

                // fmt chunk layout: audioFormat(2) channels(2) sampleRate(4)
                // byteRate(4) blockAlign(2) bitsPerSample(2). Byte rate is at offset 8.
                var rate = BitConverter.ToUInt32(data.Slice(pos + 16, 4));
                byteRate = rate > 0 ? rate : null;
            }
            else if (chunkId == "data")
            {
                // Some streaming encoders write 0 or 0xFFFFFFFF here; fall back to
                // everything after the header.
                dataSize = chunkSize is 0 or 0xFFFFFFFF
                    ? data.Length - (pos + 8)
                    : Math.Min(chunkSize, data.Length - (pos + 8));
            }

            // Chunks are word-aligned: odd sizes are padded by one byte.
            pos += 8 + (int)Math.Min(chunkSize + (chunkSize & 1), (uint)(data.Length - pos - 8));

            if (byteRate.HasValue && dataSize >= 0)
            {
                break;
            }
        }

        if (!byteRate.HasValue || byteRate.Value <= 0 || dataSize <= 0)
        {
            return false;
        }

        durationSeconds = dataSize / (double)byteRate.Value;
        return true;
    }
}
