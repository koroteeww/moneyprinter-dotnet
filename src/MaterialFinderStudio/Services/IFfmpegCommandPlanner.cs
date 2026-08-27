namespace MaterialFinderStudio.Services;

/// <summary>
/// One fully resolved scene of a render plan: a downloaded image, a synthesized
/// audio file and the exact duration the scene must occupy in the output video.
/// When <see cref="AudioStartSeconds"/>/<see cref="AudioEndSeconds"/> are set the
/// scene plays only that slice of the audio file (multiple scenes of one voiceover
/// segment share one mp3); when null the whole file is used (legacy behaviour).
/// </summary>
public sealed record PlannedScene(
    int SceneNumber,
    string ImagePath,
    string AudioPath,
    double DurationSeconds,
    string Transition,
    double? AudioStartSeconds = null,
    double? AudioEndSeconds = null);

/// <summary>
/// A complete, deterministic ffmpeg invocation: one argument per list element,
/// ready for <see cref="System.Diagnostics.ProcessStartInfo.ArgumentList"/>.
/// Paths are stored verbatim (never escaped) because ArgumentList performs no
/// shell interpretation; use <see cref="ToCommandLine"/> only for display.
/// </summary>
public sealed record FfmpegPlan(
    IReadOnlyList<string> Arguments,
    string OutputFilePath,
    double TotalDurationSeconds)
{
    /// <summary>
    /// Renders the plan as one shell-pasteable command line. Arguments that
    /// contain whitespace or quotes are wrapped in double quotes with internal
    /// double quotes escaped — display/debug convenience only.
    /// </summary>
    public string ToCommandLine()
        => string.Join(" ", Arguments.Select(QuoteForDisplay));

    private static string QuoteForDisplay(string argument)
    {
        if (argument.Length == 0 ||
            argument.Contains(' ') ||
            argument.Contains('"') ||
            argument.Contains('\''))
        {
            return "\"" + argument.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
        }

        return argument;
    }
}

public interface IFfmpegCommandPlanner
{
    /// <summary>
    /// Builds the single-invocation ffmpeg argument list for the given scenes.
    /// Pure function: no process execution, no file system access.
    /// </summary>
    FfmpegPlan Plan(IReadOnlyList<PlannedScene> scenes, string outputFilePath);
}
