using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MaterialFinderStudio.Providers.Materials.Coverr;

public sealed class CoverrImageMaterialProvider : IImageMaterialProvider
{
    private const string ProviderKey = "coverr";
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _configuration;
    private readonly ILogger<CoverrImageMaterialProvider> _logger;

    public CoverrImageMaterialProvider(
        IHttpClientFactory httpClientFactory,
        IConfiguration configuration,
        ILogger<CoverrImageMaterialProvider> logger)
    {
        _httpClientFactory = httpClientFactory;
        _configuration = configuration;
        _logger = logger;
    }

    public string Name => ProviderKey;

    public string SourceName => "Coverr";

    public async Task<IReadOnlyList<ProviderImageResult>> SearchAsync(ProviderSearchRequest request, CancellationToken cancellationToken = default)
    {
        var apiKey = _configuration["Coverr:ApiKey"] ?? _configuration["coverr:ApiKey"];
        if (string.IsNullOrWhiteSpace(apiKey) || ProviderKeyChecks.IsPlaceholder(apiKey))
        {
            _logger.LogError("Coverr is unavailable because no usable API key is configured.");
            return Array.Empty<ProviderImageResult>();
        }

        var client = _httpClientFactory.CreateClient(nameof(CoverrImageMaterialProvider));
        client.BaseAddress ??= new Uri(GetBaseUrl());
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
        client.DefaultRequestHeaders.Accept.Clear();
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        var url = BuildSearchUrl(request);
        using var response = await client.GetAsync(url, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var body = await ReadBodySafeAsync(response, cancellationToken);
            _logger.LogWarning("Coverr search failed with HTTP {StatusCode}. Response: {ResponseBody}", (int)response.StatusCode, body);
            return Array.Empty<ProviderImageResult>();
        }

        var payload = await JsonSerializer.DeserializeAsync<CoverrSearchResponse>(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
        if (payload?.Data is null || payload.Data.Count == 0)
        {
            return Array.Empty<ProviderImageResult>();
        }

        return payload.Data
            .Select(item => MapResult(item, request.Query))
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

        var client = _httpClientFactory.CreateClient(nameof(CoverrImageMaterialProvider));
        using var response = await client.GetAsync(image.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return DownloadResult.Failure($"Coverr download failed with HTTP {(int)response.StatusCode}.");
        }

        await using var sourceStream = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var fileStream = File.Create(destinationPath);
        await sourceStream.CopyToAsync(fileStream, cancellationToken);

        return DownloadResult.Success(destinationPath, new FileInfo(destinationPath).Length, response.Content.Headers.ContentType?.MediaType);
    }

    private static string GetBaseUrl() => "https://api.coverr.co/";

    private static string BuildSearchUrl(ProviderSearchRequest request)
    {
        var query = Uri.EscapeDataString(request.Query);
        var pageSize = Math.Clamp(request.MaxResults, 1, 50);
        return $"/videos?query={query}&limit={pageSize}";
    }

    private static async Task<string> ReadBodySafeAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            return await response.Content.ReadAsStringAsync(cancellationToken);
        }
        catch
        {
            return string.Empty;
        }
    }

    private static ProviderImageResult? MapResult(CoverrAsset item, string query)
    {
        var previewUrl = FirstNonEmpty(item.ThumbnailUrl, item.VideoUrl, item.PreviewUrl);
        var downloadUrl = FirstNonEmpty(item.VideoUrl, item.DownloadUrl, item.ThumbnailUrl);
        var sourceUrl = FirstNonEmpty(item.SourceUrl, item.LandingUrl, item.VideoUrl);

        if (string.IsNullOrWhiteSpace(previewUrl) || string.IsNullOrWhiteSpace(downloadUrl) || string.IsNullOrWhiteSpace(sourceUrl))
        {
            return null;
        }

        var title = FirstNonEmpty(item.Title, item.Name, $"Coverr asset {item.Id}")!;
        var sourceName = "Coverr";
        var attribution = BuildAttributionText(title, item.Author, sourceName, sourceUrl);

        return new ProviderImageResult(
            ProviderName: ProviderKey,
            AssetId: item.Id ?? sourceUrl,
            SourceUrl: sourceUrl,
            PreviewUrl: previewUrl,
            DownloadUrl: downloadUrl,
            Title: title,
            Author: item.Author,
            License: item.License,
            LicenseUrl: item.LicenseUrl,
            AttributionText: attribution,
            SourceName: sourceName,
            Query: query,
            RawJson: JsonSerializer.Serialize(item));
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

    private sealed class CoverrSearchResponse
    {
        [JsonPropertyName("data")]
        public List<CoverrAsset>? Data { get; set; }
    }

    private sealed class CoverrAsset
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("author")]
        public string? Author { get; set; }

        [JsonPropertyName("license")]
        public string? License { get; set; }

        [JsonPropertyName("license_url")]
        public string? LicenseUrl { get; set; }

        [JsonPropertyName("thumbnail_url")]
        public string? ThumbnailUrl { get; set; }

        [JsonPropertyName("preview_url")]
        public string? PreviewUrl { get; set; }

        [JsonPropertyName("video_url")]
        public string? VideoUrl { get; set; }

        [JsonPropertyName("download_url")]
        public string? DownloadUrl { get; set; }

        [JsonPropertyName("source_url")]
        public string? SourceUrl { get; set; }

        [JsonPropertyName("landing_url")]
        public string? LandingUrl { get; set; }
    }
}
