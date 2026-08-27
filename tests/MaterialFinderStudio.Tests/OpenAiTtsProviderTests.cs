using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using MaterialFinderStudio.Configuration;
using MaterialFinderStudio.Providers.Tts.OpenAi;
using MaterialFinderStudio.Providers.Tts;
using Microsoft.Extensions.Logging.Abstractions;
using OpenAI;
using Xunit;

namespace MaterialFinderStudio.Tests;

public class OpenAiTtsProviderTests
{
    [Fact]
    public async Task ApiFailureReturnsFailedResultNotThrow()
    {
        var outputFilePath = Path.Combine(
            Path.GetTempPath(),
            $"tts-selftest-{Guid.NewGuid():N}",
            "should-never-be-written.mp3");

        try
        {
            var provider = CreateProviderWithStatus(HttpStatusCode.Unauthorized);

            var result = await provider.SynthesizeAsync(
                new TtsRequest(Guid.NewGuid(), "hello world", "alloy", outputFilePath));

            Assert.False(result.IsSuccess);
            Assert.NotNull(result.ErrorMessage);
            Assert.Contains("401", result.ErrorMessage);
            Assert.Null(result.DurationSeconds);
            Assert.False(File.Exists(outputFilePath), "No file must be written when synthesis fails.");
        }
        finally
        {
            var directory = Path.GetDirectoryName(outputFilePath);
            if (directory is not null && Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private static OpenAiTtsProvider CreateProviderWithStatus(HttpStatusCode statusCode)
    {
        var handler = new StubStatusCodeHandler(statusCode);
        var httpClient = new HttpClient(handler) { BaseAddress = new Uri("https://unit-test.invalid/") };
        var clientOptions = new OpenAIClientOptions
        {
            Endpoint = new Uri("https://unit-test.invalid/"),
            Transport = new HttpClientPipelineTransport(httpClient)
        };
        var client = new OpenAIClient(new ApiKeyCredential("sk-unit-test"), clientOptions);

        return new OpenAiTtsProvider(
            new OpenAiOptions { ApiKey = "sk-unit-test", TtsModel = "gpt-4o-mini-tts" },
            NullLogger<OpenAiTtsProvider>.Instance,
            client);
    }

    private sealed class StubStatusCodeHandler(HttpStatusCode statusCode) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(
                    """{"error": {"message": "unit-test rejection", "type": "invalid_request_error"}}""",
                    System.Text.Encoding.UTF8,
                    "application/json")
            };
            return Task.FromResult(response);
        }
    }
}
