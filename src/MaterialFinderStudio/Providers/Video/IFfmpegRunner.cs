namespace MaterialFinderStudio.Providers.Video;

public interface IFfmpegRunner
{
    /// <summary>Runs "ffmpeg -version" once (cached) and reports whether the binary works.</summary>
    bool IsAvailable();

    /// <summary>First line of "ffmpeg -version" output, or null when unavailable.</summary>
    string? VersionString { get; }

    /// <summary>
    /// Runs ffmpeg with the given arguments. Never throws for process-level
    /// failures — the outcome is fully described by <see cref="FfmpegRunResult"/>.
    /// </summary>
    /// <param name="onOutput">Called per stderr line containing "time=" (progress).</param>
    Task<FfmpegRunResult> RunAsync(IReadOnlyList<string> arguments, Action<string>? onOutput, CancellationToken ct);
}

/// <summary>Outcome of one ffmpeg run. StdErrorTail keeps only the last ~8000 chars.</summary>
public sealed record FfmpegRunResult(bool IsSuccess, int ExitCode, string StdErrorTail);
