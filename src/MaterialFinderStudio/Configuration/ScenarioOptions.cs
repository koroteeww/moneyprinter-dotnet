namespace MaterialFinderStudio.Configuration;

/// <summary>
/// Controls how one voiceover segment is split into multiple visual scenes.
/// A 30 s segment with the defaults below becomes ~6 scenes of ~5 s each,
/// each showing its own image while successive slices of the same audio play.
/// </summary>
public sealed class ScenarioOptions
{
    public const string SectionName = "Scenario";

    /// <summary>Target duration of one scenario scene in seconds. Drives how many scenes the LLM must produce per voiceover segment.</summary>
    public double TargetSceneDurationSeconds { get; set; } = 5.0;

    /// <summary>Minimum allowed scene duration in seconds. Shorter computed slices fail materialization so scenes never strobe.</summary>
    public double MinSceneDurationSeconds { get; set; } = 2.0;
}
