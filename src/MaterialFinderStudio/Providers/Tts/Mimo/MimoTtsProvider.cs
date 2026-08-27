using System.Net;
using MaterialFinderStudio.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Newtonsoft.Json.Linq;

namespace MaterialFinderStudio.Providers.Tts.Mimo;

/// <summary>
/// Experimental Xiaomi MiMo TTS provider (MiMo-V2.5-TTS series), implemented
/// against the documented speech-synthesis API (mimo.mi.com/docs/en-US/
/// usage-guide/speech-synthesis): a chat-completions call where the target text
/// goes into an assistant message, an optional natural-language style
/// instruction goes into a user message, and the request carries an
/// <c>audio</c> object (<c>format</c> + <c>voice</c>). Auth uses the
/// <c>api-key</c> header. The response is a chat completion whose
/// <c>choices[0].message.audio.data</c> holds base64-encoded audio.
/// Supported output formats: <c>wav</c> (written as-is) and <c>pcm16</c>
/// (raw 24 kHz PCM16LE mono, wrapped into a WAV container so the duration can
/// be measured). Never throws: failures come back as a failed
/// <see cref="TtsResult"/>. Retries exactly once on 429/5xx with a 5-second delay.
/// </summary>
public sealed class MimoTtsProvider : ITtsProvider
{
    public string ProviderName => "MiMo";

    private const int MaxAttempts = 2;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

    // Documented sample rate of the pcm16 stream (24 kHz PCM16LE mono).
    private const int PcmSampleRateHz = 24000;

    private readonly HttpClient _httpClient;
    private readonly MiMoOptions _options;
    private readonly ILogger<MimoTtsProvider> _logger;
    private readonly Func<TimeSpan, Task> _delay;

    public MimoTtsProvider(
        IHttpClientFactory httpClientFactory,
        IOptions<MiMoOptions> options,
        ILogger<MimoTtsProvider> logger)
        : this(httpClientFactory.CreateClient(nameof(MimoTtsProvider)), options.Value, logger)
    {
    }

    // Test seam: inject a pre-wired HttpClient and an instant no-op delay.
    internal MimoTtsProvider(
        HttpClient httpClient,
        MiMoOptions options,
        ILogger<MimoTtsProvider> logger,
        Func<TimeSpan, Task>? delay = null)
    {
        _httpClient = httpClient;
        _options = options;
        _logger = logger;
        _delay = delay ?? (span => Task.Delay(span));
    }

    public async Task<TtsResult> SynthesizeAsync(TtsRequest request, CancellationToken cancellationToken = default)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(_options.BaseUrl))
            {
                throw new InvalidOperationException("MiMo:BaseUrl is not configured.");
            }

            if (string.IsNullOrWhiteSpace(_options.ApiKey))
            {
                throw new InvalidOperationException("MiMo:ApiKey is not configured (set it via user-secrets or .env).");
            }

            var outputFormat = NormalizeFormat(_options.OutputFormat);
            var audioBytes = await FetchAudioWithRetryAsync(request, outputFormat, cancellationToken);

            if (outputFormat == "pcm16")
            {
                // Raw 24 kHz PCM16LE mono is not playable on its own; wrap it in
                // a minimal WAV container so players and WavDurationReader work.
                audioBytes = WrapPcm16InWav(audioBytes, PcmSampleRateHz);
            }

            var outputDirectory = Path.GetDirectoryName(request.OutputFilePath);
            if (!string.IsNullOrEmpty(outputDirectory))
            {
                Directory.CreateDirectory(outputDirectory);
            }

            await File.WriteAllBytesAsync(request.OutputFilePath, audioBytes, cancellationToken);

            var durationSeconds = WavDurationReader.GetDurationSeconds(request.OutputFilePath, _logger);
            if (durationSeconds is null)
            {
                return new TtsResult(
                    false,
                    request.OutputFilePath,
                    null,
                    _options.Model,
                    "Synthesized file could not be parsed as WAV; duration unknown.");
            }

            _logger.LogInformation(
                "MiMo TTS synthesized {ByteCount} bytes for task {TaskItemId} model {ModelName} voice {VoiceName} duration={DurationSeconds:F2}s path={OutputFilePath}",
                audioBytes.Length,
                request.TaskItemId,
                _options.Model,
                request.VoiceName,
                durationSeconds.Value,
                request.OutputFilePath);

            return new TtsResult(true, request.OutputFilePath, durationSeconds, _options.Model, null);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "MiMo TTS synthesis failed for task {TaskItemId} voice {VoiceName} path={OutputFilePath}",
                request.TaskItemId,
                request.VoiceName,
                request.OutputFilePath);
            return new TtsResult(false, null, null, _options.Model, ex.Message);
        }
    }

    private async Task<byte[]> FetchAudioWithRetryAsync(TtsRequest request, string outputFormat, CancellationToken cancellationToken)
    {
        var endpoint = new Uri(new Uri(_options.BaseUrl.TrimEnd('/') + "/"), _options.TtsPath.TrimStart('/'));

        // Documented body: target text MUST be in the assistant message; an
        // optional user message carries natural-language style instructions.
        var messages = new JArray();
        var instruction = _options.StyleInstruction?.Trim();
        if (!string.IsNullOrEmpty(instruction))
        {
            messages.Add(new JObject { ["role"] = "user", ["content"] = instruction });
        }

        messages.Add(new JObject
        {
            ["role"] = "assistant",
            ["content"] = request.Text
        });

        var body = new JObject
        {
            ["model"] = _options.Model,
            ["messages"] = messages,
            ["audio"] = new JObject
            {
                ["format"] = outputFormat,
                ["voice"] = string.IsNullOrWhiteSpace(request.VoiceName) ? _options.Voice : request.VoiceName.Trim()
            }
        };

        Exception? lastTransient = null;

        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(body.ToString(Newtonsoft.Json.Formatting.None), System.Text.Encoding.UTF8, "application/json")
            };
            // Documented auth header is "api-key", not "Authorization: Bearer".
            httpRequest.Headers.TryAddWithoutValidation("api-key", _options.ApiKey);

            HttpResponseMessage response;
            try
            {
                response = await _httpClient.SendAsync(httpRequest, cancellationToken);
            }
            catch (HttpRequestException ex)
            {
                lastTransient = ex;
                if (attempt < MaxAttempts)
                {
                    _logger.LogWarning("MiMo TTS transport failure (attempt {Attempt}/{MaxAttempts}): {Message}", attempt, MaxAttempts, ex.Message);
                    await _delay(RetryDelay);
                    continue;
                }

                throw;
            }

            using (response)
            {
                if (response.IsSuccessStatusCode)
                {
                    return await ExtractAudioPayloadAsync(response, cancellationToken);
                }

                var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);

                if ((int)response.StatusCode == 429 || (int)response.StatusCode >= 500)
                {
                    lastTransient = new HttpRequestException(
                        $"MiMo TTS returned {(int)response.StatusCode} {response.StatusCode}: {Truncate(errorBody)}");
                    if (attempt < MaxAttempts)
                    {
                        _logger.LogWarning(
                            "MiMo TTS transient status {StatusCode} (attempt {Attempt}/{MaxAttempts}); retrying in {DelaySeconds}s",
                            (int)response.StatusCode,
                            attempt,
                            MaxAttempts,
                            RetryDelay.TotalSeconds);
                        await _delay(RetryDelay);
                        continue;
                    }

                    throw lastTransient;
                }

                throw new HttpRequestException(
                    $"MiMo TTS returned {(int)response.StatusCode} {response.StatusCode}: {Truncate(errorBody)}");
            }
        }

        throw lastTransient ?? new HttpRequestException("MiMo TTS failed after retries.");
    }

    /// <summary>
    /// Extracts base64 audio from the documented response shape:
    /// choices[0].message.audio.data. Any other shape fails clearly.
    /// </summary>
    private static async Task<byte[]> ExtractAudioPayloadAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var jsonText = await response.Content.ReadAsStringAsync(cancellationToken);
        JObject json;
        try
        {
            json = JObject.Parse(jsonText);
        }
        catch (Newtonsoft.Json.JsonReaderException ex)
        {
            throw new InvalidOperationException($"MiMo TTS returned malformed JSON: {Truncate(jsonText)}", ex);
        }

        var audioData = json.SelectToken("choices[0].message.audio.data") as JValue;
        if (audioData is null || audioData.Type != JTokenType.String)
        {
            throw new InvalidOperationException(
                "MiMo TTS response does not contain choices[0].message.audio.data (base64 audio); got keys: "
                + $"[{string.Join(", ", json.Properties().Select(p => p.Name))}].");
        }

        try
        {
            return Convert.FromBase64String(audioData.Value<string>()!);
        }
        catch (FormatException ex)
        {
            throw new InvalidOperationException("MiMo TTS field choices[0].message.audio.data is not valid base64.", ex);
        }
    }

    private static string NormalizeFormat(string? format)
    {
        var normalized = (format ?? string.Empty).Trim().ToLowerInvariant();
        return normalized switch
        {
            "pcm16" => "pcm16",
            "wav" => "wav",
            _ => throw new InvalidOperationException(
                $"MiMo:OutputFormat '{format}' is not supported by the documented MiMo TTS API (use 'wav' or 'pcm16').")
        };
    }

    /// <summary>Builds a minimal RIFF/WAVE container around raw PCM16LE mono data.</summary>
    private static byte[] WrapPcm16InWav(byte[] pcm, int sampleRateHz)
    {
        using var stream = new MemoryStream(capacity: pcm.Length + 44);
        using var writer = new BinaryWriter(stream);

        writer.Write("RIFF"u8);
        writer.Write(36 + pcm.Length);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);                     // fmt chunk size (PCM)
        writer.Write((short)1);               // audio format: PCM
        writer.Write((short)1);               // channels: mono
        writer.Write(sampleRateHz);
        writer.Write(sampleRateHz * 2);       // byte rate: sampleRate * blockAlign
        writer.Write((short)2);               // blockAlign: channels * bits/8
        writer.Write((short)16);              // bits per sample
        writer.Write("data"u8);
        writer.Write(pcm.Length);
        writer.Write(pcm);
        writer.Flush();

        return stream.ToArray();
    }

    private static string Truncate(string text)
    {
        text = text.ReplaceLineEndings(" ");
        return text.Length <= 300 ? text : text[..300] + "…";
    }
}
