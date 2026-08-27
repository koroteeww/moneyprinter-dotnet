using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MaterialFinderStudio.Providers.Materials.Pixabay;

public sealed class PixabayImageMaterialProvider : IImageMaterialProvider
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _configuration;

    public PixabayImageMaterialProvider(IHttpClientFactory httpClientFactory, IConfiguration configuration)
    {
        _httpClientFactory = httpClientFactory;
        _configuration = configuration;
    }

    public string Name => "pixabay";

    public string SourceName => "Pixabay";

    public async Task<IReadOnlyList<ProviderImageResult>> SearchAsync(ProviderSearchRequest request, CancellationToken cancellationToken = default)
    {
        var apiKey = _configuration["Pixabay:ApiKey"];
        if (string.IsNullOrWhiteSpace(apiKey) || ProviderKeyChecks.IsPlaceholder(apiKey))
        {
            return Array.Empty<ProviderImageResult>();
        }

        var client = _httpClientFactory.CreateClient(nameof(PixabayImageMaterialProvider));
        client.BaseAddress ??= new Uri("https://pixabay.com/api/");

        using var response = await client.GetAsync(BuildSearchUrl(request, apiKey), cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return Array.Empty<ProviderImageResult>();
        }

        var payload = await response.Content.ReadFromJsonAsync<PixabaySearchResponse>(cancellationToken: cancellationToken);
        if (payload?.Hits is null || payload.Hits.Count == 0)
        {
            return Array.Empty<ProviderImageResult>();
        }

        return payload.Hits
            .Select(hit => MapResult(hit, request.Query))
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

        var client = _httpClientFactory.CreateClient(nameof(PixabayImageMaterialProvider));
        using var response = await client.GetAsync(image.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return DownloadResult.Failure($"Pixabay download failed with HTTP {(int)response.StatusCode}.");
        }

        await using var sourceStream = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var fileStream = File.Create(destinationPath);
        await sourceStream.CopyToAsync(fileStream, cancellationToken);

        return DownloadResult.Success(destinationPath, new FileInfo(destinationPath).Length, response.Content.Headers.ContentType?.MediaType);
    }

    private static string BuildSearchUrl(ProviderSearchRequest request, string apiKey)
    {
        var query = Uri.EscapeDataString(request.Query);
        var pageSize = Math.Clamp(request.MaxResults, 1, 200);
        return $"?key={Uri.EscapeDataString(apiKey.Trim())}&q={query}&image_type=photo&per_page={pageSize}&safesearch=true";
    }

    private static ProviderImageResult? MapResult(PixabayHit hit, string query)
    {
        var previewUrl = FirstNonEmpty(hit.PreviewUrl, hit.WebformatUrl, hit.LargeImageUrl, hit.FullHdUrl, hit.ImageUrl);
        var downloadUrl = FirstNonEmpty(hit.LargeImageUrl, hit.FullHdUrl, hit.ImageUrl, hit.WebformatUrl, hit.PreviewUrl);
        var sourceUrl = hit.PageUrl;

        if (string.IsNullOrWhiteSpace(previewUrl) || string.IsNullOrWhiteSpace(downloadUrl) || string.IsNullOrWhiteSpace(sourceUrl))
        {
            return null;
        }

        var title = string.IsNullOrWhiteSpace(hit.Tags) ? $"Pixabay image {hit.Id}" : hit.Tags;
        var author = hit.User;
        var sourceName = "Pixabay";
        var attribution = BuildAttributionText(title, author, sourceName, sourceUrl);

        return new ProviderImageResult(
            ProviderName: "pixabay",
            AssetId: hit.Id.ToString(),
            SourceUrl: sourceUrl,
            PreviewUrl: previewUrl,
            DownloadUrl: downloadUrl,
            Title: title,
            Author: author,
            License: "Pixabay License",
            LicenseUrl: "https://pixabay.com/service/license-summary/",
            AttributionText: attribution,
            SourceName: sourceName,
            Query: query,
            Width: hit.ImageWidth > 0 ? hit.ImageWidth : null,
            Height: hit.ImageHeight > 0 ? hit.ImageHeight : null,
            RawJson: JsonSerializer.Serialize(hit));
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

    private sealed class PixabaySearchResponse
    {
        [JsonPropertyName("totalHits")]
        public int TotalHits { get; set; }

        [JsonPropertyName("hits")]
        public List<PixabayHit>? Hits { get; set; }
    }

    private sealed class PixabayHit
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("pageURL")]
        public string? PageUrl { get; set; }

        [JsonPropertyName("tags")]
        public string? Tags { get; set; }

        [JsonPropertyName("user")]
        public string? User { get; set; }

        [JsonPropertyName("previewURL")]
        public string? PreviewUrl { get; set; }

        [JsonPropertyName("webformatURL")]
        public string? WebformatUrl { get; set; }

        [JsonPropertyName("largeImageURL")]
        public string? LargeImageUrl { get; set; }

        [JsonPropertyName("fullHDURL")]
        public string? FullHdUrl { get; set; }

        [JsonPropertyName("imageURL")]
        public string? ImageUrl { get; set; }

        [JsonPropertyName("webformatWidth")]
        public int WebformatWidth { get; set; }

        [JsonPropertyName("webformatHeight")]
        public int WebformatHeight { get; set; }

        [JsonPropertyName("imageWidth")]
        public int ImageWidth { get; set; }

        [JsonPropertyName("imageHeight")]
        public int ImageHeight { get; set; }

        [JsonPropertyName("views")]
        public int Views { get; set; }

        [JsonPropertyName("downloads")]
        public int Downloads { get; set; }

        [JsonPropertyName("likes")]
        public int Likes { get; set; }

        [JsonPropertyName("comments")]
        public int Comments { get; set; }

        [JsonPropertyName("user_id")]
        public int UserId { get; set; }
    }
}
