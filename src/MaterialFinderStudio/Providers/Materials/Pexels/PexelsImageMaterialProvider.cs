using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace MaterialFinderStudio.Providers.Materials.Pexels;

public sealed class PexelsImageMaterialProvider : IImageMaterialProvider
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _configuration;

    public PexelsImageMaterialProvider(IHttpClientFactory httpClientFactory, IConfiguration configuration)
    {
        _httpClientFactory = httpClientFactory;
        _configuration = configuration;
    }

    public string Name => "pexels";

    public string SourceName => "Pexels";

    public async Task<IReadOnlyList<ProviderImageResult>> SearchAsync(ProviderSearchRequest request, CancellationToken cancellationToken = default)
    {
        var apiKey = _configuration["Pexels:ApiKey"];
        if (string.IsNullOrWhiteSpace(apiKey) || ProviderKeyChecks.IsPlaceholder(apiKey))
        {
            return Array.Empty<ProviderImageResult>();
        }

        var client = _httpClientFactory.CreateClient(nameof(PexelsImageMaterialProvider));
        client.BaseAddress ??= new Uri("https://api.pexels.com/v1/");

        using var httpRequest = new HttpRequestMessage(HttpMethod.Get, BuildSearchUrl(request));
        httpRequest.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", apiKey.Trim());

        using var response = await client.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return Array.Empty<ProviderImageResult>();
        }

        var payload = await response.Content.ReadFromJsonAsync<PexelsSearchResponse>(cancellationToken: cancellationToken);
        if (payload?.Photos is null || payload.Photos.Count == 0)
        {
            return Array.Empty<ProviderImageResult>();
        }

        return payload.Photos
            .Select(photo => MapResult(photo, request.Query))
            .Where(result => result is not null)
            .Take(request.MaxResults)
            .Cast<ProviderImageResult>()
            .ToArray();
    }

    public async Task<DownloadResult> DownloadAsync(ProviderImageResult image, string destinationPath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(image.DownloadUrl))
        {
            return DownloadResult.Failure("The provider result does not include a downloadable URL.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);

        var client = _httpClientFactory.CreateClient(nameof(PexelsImageMaterialProvider));
        using var response = await client.GetAsync(image.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return DownloadResult.Failure($"Pexels download failed with HTTP {(int)response.StatusCode}.");
        }

        await using var sourceStream = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var fileStream = File.Create(destinationPath);
        await sourceStream.CopyToAsync(fileStream, cancellationToken);

        return DownloadResult.Success(destinationPath, new FileInfo(destinationPath).Length, response.Content.Headers.ContentType?.MediaType);
    }

    private static string BuildSearchUrl(ProviderSearchRequest request)
    {
        var query = Uri.EscapeDataString(request.Query);
        var pageSize = Math.Clamp(request.MaxResults, 1, 80);
        return $"search?query={query}&per_page={pageSize}&orientation=landscape";
    }

    private static ProviderImageResult? MapResult(PexelsPhoto photo, string query)
    {
        var previewUrl = FirstNonEmpty(photo.Src?.Medium, photo.Src?.Small, photo.Src?.Large, photo.Src?.Original);
        var downloadUrl = FirstNonEmpty(photo.Src?.Original, photo.Src?.Large2X, photo.Src?.Large, photo.Src?.Medium, photo.Src?.Small);
        var sourceUrl = photo.Url;

        if (string.IsNullOrWhiteSpace(previewUrl) || string.IsNullOrWhiteSpace(downloadUrl) || string.IsNullOrWhiteSpace(sourceUrl))
        {
            return null;
        }

        var title = photo.Alt ?? $"Pexels photo {photo.Id}";
        var author = photo.Photographer;
        var sourceName = "Pexels";
        var attribution = BuildAttributionText(title, author, sourceName, sourceUrl);

        return new ProviderImageResult(
            ProviderName: "pexels",
            AssetId: photo.Id.ToString(),
            SourceUrl: sourceUrl,
            PreviewUrl: previewUrl,
            DownloadUrl: downloadUrl,
            Title: title,
            Author: author,
            License: "Pexels License",
            LicenseUrl: "https://www.pexels.com/license/",
            AttributionText: attribution,
            SourceName: sourceName,
            Query: query,
            Width: photo.Width > 0 ? photo.Width : null,
            Height: photo.Height > 0 ? photo.Height : null,
            RawJson: null);
    }

    private static string? FirstNonEmpty(params string?[] values)
        => values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

    private static string BuildAttributionText(string title, string? author, string sourceName, string sourceUrl)
    {
        var parts = new List<string> { title, sourceName };

        if (!string.IsNullOrWhiteSpace(author))
        {
            parts.Add($"by {author}");
        }

        parts.Add(sourceUrl);
        return string.Join(" | ", parts);
    }

    private sealed class PexelsSearchResponse
    {
        [JsonPropertyName("photos")]
        public List<PexelsPhoto>? Photos { get; set; }
    }

    private sealed class PexelsPhoto
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("width")]
        public int Width { get; set; }

        [JsonPropertyName("height")]
        public int Height { get; set; }

        [JsonPropertyName("url")]
        public string? Url { get; set; }

        [JsonPropertyName("photographer")]
        public string? Photographer { get; set; }

        [JsonPropertyName("alt")]
        public string? Alt { get; set; }

        [JsonPropertyName("src")]
        public PexelsPhotoSrc? Src { get; set; }
    }

    private sealed class PexelsPhotoSrc
    {
        [JsonPropertyName("original")]
        public string? Original { get; set; }

        [JsonPropertyName("large2x")]
        public string? Large2X { get; set; }

        [JsonPropertyName("large")]
        public string? Large { get; set; }

        [JsonPropertyName("medium")]
        public string? Medium { get; set; }

        [JsonPropertyName("small")]
        public string? Small { get; set; }
    }
}
