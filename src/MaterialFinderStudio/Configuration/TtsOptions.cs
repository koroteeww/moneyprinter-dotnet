namespace MaterialFinderStudio.Configuration;

public sealed class TtsOptions
{
    public const string SectionName = "Tts";

    /// <summary>"OpenAI", "MiMo", or empty = TTS disabled.</summary>
    public string Provider { get; set; } = string.Empty;

    public string Voice { get; set; } = "alloy";

    public int MaxCharactersPerSegment { get; set; } = 4000;

    /// <summary>Target minimum segment length used when merging short paragraphs.</summary>
    public int MinCharactersPerSegment { get; set; } = 200;
}
