namespace MaterialFinderStudio.Configuration;

public class OpenAiOptions
{
    public const string SectionName = "OpenAI";

    public string ApiKey { get; set; } = string.Empty;

    public string DefaultModel { get; set; } = "gpt-4o-mini";

    /// <summary>Model used for speech synthesis (TTS). Same API key as chat.</summary>
    public string TtsModel { get; set; } = "gpt-4o-mini-tts";
}
