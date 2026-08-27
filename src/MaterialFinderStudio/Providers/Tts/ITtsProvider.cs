namespace MaterialFinderStudio.Providers.Tts;

/// <summary>
/// One synthesis request: turn <see cref="Text"/> into an audio file on disk.
/// The output path is decided by the caller (voiceover service), not the provider,
/// so file layout stays deterministic across providers.
/// </summary>
public sealed record TtsRequest(
    Guid TaskItemId,
    string Text,
    string VoiceName,
    string OutputFilePath);

/// <summary>
/// Result of a single synthesis attempt. <see cref="DurationSeconds"/> must be
/// measured from the produced file, never guessed.
/// </summary>
public sealed record TtsResult(
    bool IsSuccess,
    string? AudioFilePath,
    double? DurationSeconds,
    string? ModelName,
    string? ErrorMessage);

public interface ITtsProvider
{
    string ProviderName { get; }

    Task<TtsResult> SynthesizeAsync(TtsRequest request, CancellationToken cancellationToken = default);
}
