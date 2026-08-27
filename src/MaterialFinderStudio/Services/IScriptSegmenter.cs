namespace MaterialFinderStudio.Services;

/// <summary>One ordered piece of narration text ready for TTS synthesis.</summary>
public sealed record ScriptSegment(int SceneNumber, int OrderIndex, string Text);

public interface IScriptSegmenter
{
    /// <summary>
    /// Splits a script into ordered TTS segments.
    /// When <paramref name="scenesJson"/> contains a valid scenes array, one
    /// segment per scene is produced (SceneNumber 1..N). Otherwise the script
    /// is split on paragraph breaks and merged/split so each segment is at
    /// most <paramref name="maxCharactersPerSegment"/> and, where possible,
    /// at least <paramref name="minCharactersPerSegment"/> characters long.
    /// Un-scened segments get SceneNumber 0.
    /// </summary>
    IReadOnlyList<ScriptSegment> Segment(
        string scriptText,
        string? scenesJson,
        int maxCharactersPerSegment,
        int minCharactersPerSegment);
}
