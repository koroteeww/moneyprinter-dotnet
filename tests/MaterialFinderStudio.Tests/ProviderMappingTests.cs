using System.Net;
using MaterialFinderStudio.Providers.Materials;
using MaterialFinderStudio.Providers.Materials.Pexels;
using MaterialFinderStudio.Providers.Materials.Pixabay;
using Microsoft.Extensions.Configuration;

namespace MaterialFinderStudio.Tests;

using Xunit;

/// <summary>
/// Verifies that each image provider maps real Width/Height values from its
/// API payload into ProviderImageResult, and that missing fields become null
/// (never zero).
/// </summary>
public class ProviderMappingTests
{
    [Fact]
    public async Task Pixabay_MapsDimensions()
    {
        var payload = """
            {
              "totalHits": 1,
              "hits": [
                {
                  "id": 123,
                  "pageURL": "https://pixabay.com/photos/test-123/",
                  "tags": "stadium, football",
                  "user": "tester",
                  "previewURL": "https://pixabay.com/get/preview.jpg",
                  "webformatURL": "https://pixabay.com/get/web.jpg",
                  "largeImageURL": "https://pixabay.com/get/large.jpg",
                  "imageWidth": 1920,
                  "imageHeight": 1080
                }
              ]
            }
            """;

        var results = await SearchViaPixabayAsync(payload);

        var result = Assert.Single(results);
        Assert.Equal(1920, result.Width);
        Assert.Equal(1080, result.Height);
    }

    [Fact]
    public async Task Pexels_MapsDimensions()
    {
        var payload = """
            {
              "photos": [
                {
                  "id": 456,
                  "width": 4000,
                  "height": 2500,
                  "url": "https://www.pexels.com/photo/test-456/",
                  "photographer": "Test Photographer",
                  "alt": "A test photo",
                  "src": {
                    "original": "https://images.pexels.com/photos/456/original.jpg",
                    "large2x": "https://images.pexels.com/photos/456/large2x.jpg",
                    "large": "https://images.pexels.com/photos/456/large.jpg",
                    "medium": "https://images.pexels.com/photos/456/medium.jpg",
                    "small": "https://images.pexels.com/photos/456/small.jpg"
                  }
                }
              ]
            }
            """;

        var results = await SearchViaPexelsAsync(payload);

        var result = Assert.Single(results);
        Assert.Equal(4000, result.Width);
        Assert.Equal(2500, result.Height);
    }

    [Fact]
    public async Task MissingDimensionsBecomeNull()
    {
        // Pixabay hit without imageWidth/imageHeight.
        var pixabayPayload = """
            {
              "totalHits": 1,
              "hits": [
                {
                  "id": 789,
                  "pageURL": "https://pixabay.com/photos/test-789/",
                  "tags": "ball",
                  "user": "tester",
                  "previewURL": "https://pixabay.com/get/preview.jpg",
                  "webformatURL": "https://pixabay.com/get/web.jpg",
                  "largeImageURL": "https://pixabay.com/get/large.jpg"
                }
              ]
            }
            """;

        var pixabayResults = await SearchViaPixabayAsync(pixabayPayload);
        var pixabayResult = Assert.Single(pixabayResults);
        Assert.Null(pixabayResult.Width);
        Assert.Null(pixabayResult.Height);

        // Pexels photo without width/height.
        var pexelsPayload = """
            {
              "photos": [
                {
                  "id": 987,
                  "url": "https://www.pexels.com/photo/test-987/",
                  "photographer": "Test Photographer",
                  "alt": "Another test photo",
                  "src": {
                    "original": "https://images.pexels.com/photos/987/original.jpg",
                    "medium": "https://images.pexels.com/photos/987/medium.jpg"
                  }
                }
              ]
            }
            """;

        var pexelsResults = await SearchViaPexelsAsync(pexelsPayload);
        var pexelsResult = Assert.Single(pexelsResults);
        Assert.Null(pexelsResult.Width);
        Assert.Null(pexelsResult.Height);
    }

    private static async Task<IReadOnlyList<ProviderImageResult>> SearchViaPixabayAsync(string jsonPayload)
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(jsonPayload, System.Text.Encoding.UTF8, "application/json")
        });

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Pixabay:ApiKey"] = "test-api-key-12345"
            })
            .Build();

        var provider = new PixabayImageMaterialProvider(
            new StubHttpClientFactory(handler),
            configuration);

        return await provider.SearchAsync(new ProviderSearchRequest(
            Guid.NewGuid(), "world cup stadium", MaxResults: 10));
    }

    private static async Task<IReadOnlyList<ProviderImageResult>> SearchViaPexelsAsync(string jsonPayload)
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(jsonPayload, System.Text.Encoding.UTF8, "application/json")
        });

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Pexels:ApiKey"] = "test-api-key-12345"
            })
            .Build();

        var provider = new PexelsImageMaterialProvider(
            new StubHttpClientFactory(handler),
            configuration);

        return await provider.SearchAsync(new ProviderSearchRequest(
            Guid.NewGuid(), "world cup stadium", MaxResults: 10));
    }
}

/// <summary>
/// HTTP message handler returning canned responses; records every request seen.
/// </summary>
public sealed class StubHttpMessageHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

    public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        => _responder = responder;

    public List<HttpRequestMessage> Requests { get; } = new();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        return Task.FromResult(_responder(request));
    }
}

/// <summary>
/// Minimal IHttpClientFactory handing out clients bound to a shared handler.
/// </summary>
public sealed class StubHttpClientFactory : IHttpClientFactory
{
    private readonly HttpMessageHandler _handler;

    public StubHttpClientFactory(HttpMessageHandler handler) => _handler = handler;

    public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
}
