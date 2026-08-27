using MaterialFinderStudio.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenAI;
using OpenAI.Audio;

namespace MaterialFinderStudio.Providers.Tts.OpenAi;

/// <summary>
/// Real speech synthesis via the official OpenAI .NET SDK. Each call produces one
/// MP3 file at <see cref="TtsRequest.OutputFilePath"/> whose real duration is
/// measured from the file itself. Never throws: failures come back as a failed
/// <see cref="TtsResult"/> so the caller can record them per segment.
/// </summary>
public sealed class OpenAiTtsProvider : ITtsProvider
{
    public string ProviderName => "OpenAI";

    private readonly OpenAiOptions _options;
    private readonly ILogger<OpenAiTtsProvider> _logger;
    private readonly OpenAIClient? _clientOverride;

    public OpenAiTtsProvider(IOptions<OpenAiOptions> options, ILogger<OpenAiTtsProvider> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    // Test seam: inject an OpenAIClient wired to a fake transport.
    internal OpenAiTtsProvider(OpenAiOptions options, ILogger<OpenAiTtsProvider> logger, OpenAIClient clientOverride)
    {
        _options = options;
        _logger = logger;
        _clientOverride = clientOverride;
    }

    public async Task<TtsResult> SynthesizeAsync(TtsRequest request, CancellationToken cancellationToken = default)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(_options.ApiKey))
            {
                throw new InvalidOperationException(
                    "OpenAI:ApiKey is not configured (set it via user-secrets or .env).");
            }

            var model = string.IsNullOrWhiteSpace(_options.TtsModel) ? "gpt-4o-mini-tts" : _options.TtsModel;
            var voice = ParseVoice(request.VoiceName);

            var client = _clientOverride ?? new OpenAIClient(_options.ApiKey);
            var audioClient = client.GetAudioClient(model);

            // The API default response format is MP3, which is exactly what
            // Mp3DurationReader parses; nothing to override here.
            var speech = await audioClient.GenerateSpeechAsync(
                request.Text,
                voice,
                cancellationToken: cancellationToken);

            var outputDirectory = Path.GetDirectoryName(request.OutputFilePath);
            if (!string.IsNullOrEmpty(outputDirectory))
            {
                Directory.CreateDirectory(outputDirectory);
            }

            await using (var fileStream = File.Create(request.OutputFilePath))
            await using (var speechStream = speech.Value.ToStream())
            {
                await speechStream.CopyToAsync(fileStream, cancellationToken);
            }

            var durationSeconds = Mp3DurationReader.GetDurationSeconds(request.OutputFilePath, _logger);
            if (durationSeconds is null)
            {
                return new TtsResult(
                    false,
                    request.OutputFilePath,
                    null,
                    model,
                    "Synthesized file could not be parsed as MP3; duration unknown.");
            }

            _logger.LogInformation(
                "OpenAI TTS synthesized {ByteCount} bytes for task {TaskItemId} model {ModelName} voice {VoiceName} duration={DurationSeconds:F2}s path={OutputFilePath}",
                new FileInfo(request.OutputFilePath).Length,
                request.TaskItemId,
                model,
                voice,
                durationSeconds.Value,
                request.OutputFilePath);

            return new TtsResult(true, request.OutputFilePath, durationSeconds, model, null);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "OpenAI TTS synthesis failed for task {TaskItemId} voice {VoiceName} path={OutputFilePath}",
                request.TaskItemId,
                request.VoiceName,
                request.OutputFilePath);
            return new TtsResult(false, null, null, _options.TtsModel, ex.Message);
        }
    }

    // GeneratedSpeechVoice is an extensible struct (not an enum); constructing it
    // from the raw string passes any supported voice name straight through.
    private static GeneratedSpeechVoice ParseVoice(string? voiceName)
    {
        return new GeneratedSpeechVoice(
            string.IsNullOrWhiteSpace(voiceName) ? "alloy" : voiceName.Trim());
    }
}
