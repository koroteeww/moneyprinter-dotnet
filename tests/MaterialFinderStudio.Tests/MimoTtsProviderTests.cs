using System.Net;
using MaterialFinderStudio.Configuration;
using MaterialFinderStudio.Providers.Tts;
using MaterialFinderStudio.Providers.Tts.Mimo;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace MaterialFinderStudio.Tests;

/// <summary>
/// Tests for the MiMo TTS provider against the documented API contract
/// (mimo.mi.com/docs/en-US/usage-guide/speech-synthesis): chat-completions
/// endpoint, "api-key" auth header, assistant message carries the target text,
/// response audio is base64 at choices[0].message.audio.data.
/// </summary>
public class MimoTtsProviderTests
{
    [Fact]
    public async Task SuccessfulResponseWritesFileAndReturnsDuration()
    {
        var outputFilePath = Path.Combine(
            Path.GetTempPath(),
            $"mimo-tts-test-{Guid.NewGuid():N}",
            "segment.wav");

        try
        {
            // PCM 8000 Hz mono 8-bit, 16000 data bytes => exactly 2.0 seconds.
            var wavBytes = BuildWav(sampleRateHz: 8000, channels: 1, bitsPerSample: 8, dataByteCount: 16000);
            HttpRequestMessage? capturedRequest = null;
            var handler = new StubHandler((_, _) => ChatCompletionResponse(wavBytes));
            handler.OnRequest = request => capturedRequest = request;

            var provider = CreateProvider(handler);

            var result = await provider.SynthesizeAsync(
                new TtsRequest(Guid.NewGuid(), "hello world", "Chloe", outputFilePath));

            Assert.True(result.IsSuccess);
            Assert.True(File.Exists(outputFilePath), "Audio file must be written on success.");
            Assert.NotNull(result.DurationSeconds);
            Assert.Equal(2.0, result.DurationSeconds.Value, precision: 6);
            Assert.Equal("mimo-v2.5-tts", result.ModelName);
            Assert.Null(result.ErrorMessage);
            Assert.Equal(1, handler.InvocationCount);

            // Documented contract checks on the outgoing request.
            Assert.NotNull(capturedRequest);
            Assert.True(capturedRequest.Headers.Contains("api-key"), "Auth must use the documented 'api-key' header.");
            Assert.EndsWith("/v1/chat/completions", capturedRequest.RequestUri!.AbsolutePath);
        }
        finally
        {
            DeleteTempDirectory(outputFilePath);
        }
    }

    [Fact]
    public async Task RequestBodyFollowsDocumentedShape()
    {
        var outputFilePath = Path.Combine(
            Path.GetTempPath(),
            $"mimo-tts-test-{Guid.NewGuid():N}",
            "segment.wav");

        try
        {
            var wavBytes = BuildWav(sampleRateHz: 8000, channels: 1, bitsPerSample: 8, dataByteCount: 8000);
            string? capturedBody = null;
            var handler = new StubHandler((_, body) =>
            {
                capturedBody = body;
                return ChatCompletionResponse(wavBytes);
            });

            var options = DefaultOptions();
            options.StyleInstruction = "Bright, upbeat tone.";
            var provider = CreateProvider(handler, options);

            var result = await provider.SynthesizeAsync(
                new TtsRequest(Guid.NewGuid(), "hello world", "Chloe", outputFilePath));

            Assert.True(result.IsSuccess);
            Assert.NotNull(capturedBody);

            var body = Newtonsoft.Json.Linq.JObject.Parse(capturedBody);
            Assert.Equal("mimo-v2.5-tts", (string?)body["model"]);
            var messages = (Newtonsoft.Json.Linq.JArray)body["messages"]!;
            Assert.Equal(2, messages.Count);
            Assert.Equal("user", (string?)messages[0]!["role"]);
            Assert.Equal("Bright, upbeat tone.", (string?)messages[0]!["content"]);
            Assert.Equal("assistant", (string?)messages[1]!["role"]);
            Assert.Equal("hello world", (string?)messages[1]!["content"]);
            Assert.Equal("wav", (string?)body["audio"]!["format"]);
            Assert.Equal("Chloe", (string?)body["audio"]!["voice"]);
        }
        finally
        {
            DeleteTempDirectory(outputFilePath);
        }
    }

    [Fact]
    public async Task Pcm16ResponseIsWrappedIntoWavContainer()
    {
        var outputFilePath = Path.Combine(
            Path.GetTempPath(),
            $"mimo-tts-test-{Guid.NewGuid():N}",
            "segment.wav");

        try
        {
            // 24000 Hz * 2 bytes * 1 s of raw PCM16LE mono.
            var pcmBytes = new byte[48000];
            var handler = new StubHandler((_, _) => ChatCompletionResponse(ChatCompletionJson(pcmBytes)));

            var options = DefaultOptions();
            options.OutputFormat = "pcm16";
            var provider = CreateProvider(handler, options);

            var result = await provider.SynthesizeAsync(
                new TtsRequest(Guid.NewGuid(), "hello world", "mimo_default", outputFilePath));

            Assert.True(result.IsSuccess);
            Assert.NotNull(result.DurationSeconds);
            Assert.InRange(result.DurationSeconds.Value, 0.99, 1.01);
        }
        finally
        {
            DeleteTempDirectory(outputFilePath);
        }
    }

    [Fact]
    public async Task RateLimitRetriesOnceThenSucceeds()
    {
        var outputFilePath = Path.Combine(
            Path.GetTempPath(),
            $"mimo-tts-test-{Guid.NewGuid():N}",
            "segment.wav");

        try
        {
            var wavBytes = BuildWav(sampleRateHz: 8000, channels: 1, bitsPerSample: 8, dataByteCount: 8000);
            var delays = new List<TimeSpan>();
            var handler = new StubHandler((call, _) => call == 1
                ? StatusResponse(HttpStatusCode.TooManyRequests)
                : ChatCompletionResponse(wavBytes));

            var provider = CreateProvider(handler, onDelay: delay => delays.Add(delay));

            var result = await provider.SynthesizeAsync(
                new TtsRequest(Guid.NewGuid(), "hello world", "mimo_default", outputFilePath));

            Assert.True(result.IsSuccess);
            Assert.Equal(2, handler.InvocationCount);
            var singleDelay = Assert.Single(delays);
            Assert.Equal(TimeSpan.FromSeconds(5), singleDelay);
        }
        finally
        {
            DeleteTempDirectory(outputFilePath);
        }
    }

    [Fact]
    public async Task PermanentErrorFailsWithoutRetry()
    {
        var outputFilePath = Path.Combine(
            Path.GetTempPath(),
            $"mimo-tts-test-{Guid.NewGuid():N}",
            "should-never-be-written.wav");

        try
        {
            var handler = new StubHandler((_, _) => StatusResponse(HttpStatusCode.Unauthorized));

            var provider = CreateProvider(handler);

            var result = await provider.SynthesizeAsync(
                new TtsRequest(Guid.NewGuid(), "hello world", "mimo_default", outputFilePath));

            Assert.False(result.IsSuccess);
            Assert.NotNull(result.ErrorMessage);
            Assert.Contains("401", result.ErrorMessage);
            Assert.Null(result.DurationSeconds);
            Assert.False(File.Exists(outputFilePath), "No file must be written when synthesis fails.");
            Assert.Equal(1, handler.InvocationCount);
        }
        finally
        {
            DeleteTempDirectory(outputFilePath);
        }
    }

    [Fact]
    public async Task UnrecognizedJsonShapeFailsClearly()
    {
        var outputFilePath = Path.Combine(
            Path.GetTempPath(),
            $"mimo-tts-test-{Guid.NewGuid():N}",
            "should-never-be-written.wav");

        try
        {
            var handler = new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"unexpected": 1}""", System.Text.Encoding.UTF8, "application/json")
            });

            var provider = CreateProvider(handler);

            var result = await provider.SynthesizeAsync(
                new TtsRequest(Guid.NewGuid(), "hello world", "mimo_default", outputFilePath));

            Assert.False(result.IsSuccess);
            Assert.Contains("choices[0].message.audio.data", result.ErrorMessage);
            Assert.False(File.Exists(outputFilePath));
        }
        finally
        {
            DeleteTempDirectory(outputFilePath);
        }
    }

    private static MimoTtsProvider CreateProvider(
        StubHandler handler,
        MiMoOptions? options = null,
        Action<TimeSpan>? onDelay = null)
    {
        Func<TimeSpan, Task>? delay = onDelay is null
            ? null
            : span =>
            {
                onDelay(span);
                return Task.CompletedTask;
            };

        var httpClient = new HttpClient(handler) { BaseAddress = new Uri("https://unit-test.invalid/") };

        return new MimoTtsProvider(httpClient, options ?? DefaultOptions(), NullLogger<MimoTtsProvider>.Instance, delay);
    }

    private static MiMoOptions DefaultOptions() => new()
    {
        BaseUrl = "https://api.xiaomimimo.com",
        ApiKey = "mimo-unit-test-key",
        Model = "mimo-v2.5-tts",
        Voice = "mimo_default",
        OutputFormat = "wav",
        TtsPath = "/v1/chat/completions",
        StyleInstruction = string.Empty
    };

    private static HttpResponseMessage ChatCompletionResponse(byte[] audioBytes) =>
        ChatCompletionResponse(ChatCompletionJson(audioBytes));

    private static HttpResponseMessage ChatCompletionResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
    };

    private static string ChatCompletionJson(byte[] audioBytes) =>
        "{\"choices\": [{\"message\": {\"role\": \"assistant\", \"audio\": {\"data\": \""
        + Convert.ToBase64String(audioBytes)
        + "\"}}}]}";

    private static HttpResponseMessage StatusResponse(HttpStatusCode statusCode) => new(statusCode)
    {
        Content = new StringContent("""{"error": {"message": "unit-test rejection"}}""", System.Text.Encoding.UTF8, "application/json")
    };

    private static byte[] BuildWav(int sampleRateHz, int channels, int bitsPerSample, int dataByteCount)
    {
        var blockAlign = channels * bitsPerSample / 8;
        var byteRate = sampleRateHz * blockAlign;

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);

        writer.Write("RIFF"u8);
        writer.Write(4 + (8 + 16) + (8 + dataByteCount));
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)channels);
        writer.Write(sampleRateHz);
        writer.Write(byteRate);
        writer.Write((short)blockAlign);
        writer.Write((short)bitsPerSample);
        writer.Write("data"u8);
        writer.Write(dataByteCount);
        writer.Write(new byte[dataByteCount]);
        writer.Flush();

        return stream.ToArray();
    }

    private static void DeleteTempDirectory(string filePath)
    {
        var directory = Path.GetDirectoryName(filePath);
        if (directory is not null && Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// Fake transport: responder receives the 1-based call number and the JSON
    /// request body, so tests can assert on the documented request shape.
    /// </summary>
    private sealed class StubHandler(Func<int, string, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public int InvocationCount { get; private set; }

        public Action<HttpRequestMessage>? OnRequest { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            InvocationCount++;
            OnRequest?.Invoke(request);

            var body = request.Content is null
                ? string.Empty
                : request.Content.ReadAsStringAsync(cancellationToken).GetAwaiter().GetResult();

            return Task.FromResult(responder(InvocationCount, body));
        }
    }
}
