namespace MaterialFinderStudio.Configuration;

/// <summary>
/// Output and timing parameters for the ffmpeg render pipeline (slices B6/B7).
/// Scene durations are always computed from real audio durations plus
/// <see cref="ScenePaddingSeconds"/> — never from LLM guesses.
/// </summary>
public sealed class RenderOptions
{
    public const string SectionName = "Render";

    public int Width { get; set; } = 1920;

    public int Height { get; set; } = 1080;

    public int Fps { get; set; } = 30;

    /// <summary>
    /// Extra seconds added on top of each voiceover segment duration so the
    /// visual scene outlives its audio slightly.
    /// </summary>
    public double ScenePaddingSeconds { get; set; } = 0.4;

    /// <summary>Duration of the fade-in applied to scenes whose transition is "fade".</summary>
    public double FadeDurationSeconds { get; set; } = 0.5;

    /// <summary>
    /// Path to the ffmpeg executable. Default "ffmpeg" resolves from PATH;
    /// set an absolute path when ffmpeg is not on PATH.
    /// </summary>
    public string FfmpegPath { get; set; } = "ffmpeg";

    /// <summary>Hard timeout for one ffmpeg render run, in minutes.</summary>
    public int TimeoutMinutes { get; set; } = 30;
}
