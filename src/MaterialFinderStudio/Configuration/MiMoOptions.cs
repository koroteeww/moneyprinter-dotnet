namespace MaterialFinderStudio.Configuration;

/// <summary>
/// Configuration for the experimental Xiaomi MiMo TTS provider
/// (MiMo-V2.5-TTS series, documented at mimo.mi.com/docs/en-US/usage-guide/
/// speech-synthesis). All values come from configuration only:
///   "MiMo": { "BaseUrl": "...", "ApiKey": "...", "Model": "...", ... }
///   .env: MiMo__ApiKey=...
/// </summary>
public class MiMoOptions
{
    public const string SectionName = "MiMo";

    /// <summary>API root per docs: https://api.xiaomimimo.com</summary>
    public string BaseUrl { get; set; } = "https://api.xiaomimimo.com";

    /// <summary>Sent as the documented "api-key" request header.</summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>One of the documented TTS models: mimo-v2.5-tts (built-in voices),
    /// mimo-v2.5-tts-voicedesign, or mimo-v2.5-tts-voiceclone.</summary>
    public string Model { get; set; } = "mimo-v2.5-tts";

    /// <summary>Built-in voice ID, e.g. mimo_default, Chloe, Dean, Mia, Milo.</summary>
    public string Voice { get; set; } = "mimo_default";

    /// <summary>Documented audio formats: "wav" (default) or "pcm16"
    /// (raw 24 kHz PCM16LE mono, wrapped into a WAV container on save).</summary>
    public string OutputFormat { get; set; } = "wav";

    /// <summary>Path of the chat-completions endpoint relative to BaseUrl.</summary>
    public string TtsPath { get; set; } = "/v1/chat/completions";

    /// <summary>
    /// Optional natural-language style instruction placed in the user message
    /// (e.g. "Bright, upbeat tone, slightly fast pace"). Empty = no user message.
    /// </summary>
    public string StyleInstruction { get; set; } = string.Empty;
}
