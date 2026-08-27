using System.Net.Http.Json;
using System.Net.Http.Headers;
using System.Text.Json.Serialization;
using MaterialFinderStudio.Providers.Storage;
using Microsoft.Extensions.Logging;

namespace MaterialFinderStudio.Providers.Materials.Wikimedia;

public sealed class WikimediaImageMaterialProvider : IImageMaterialProvider
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _configuration;
    private readonly IFileStorageService _fileStorageService;
    private readonly ILogger<WikimediaImageMaterialProvider> _logger;

    public WikimediaImageMaterialProvider(IHttpClientFactory httpClientFactory, IConfiguration configuration, IFileStorageService fileStorageService, ILogger<WikimediaImageMaterialProvider> logger)
    {
        _httpClientFactory = httpClientFactory;
        _configuration = configuration;
        _fileStorageService = fileStorageService;
        _logger = logger;
    }

    public string Name => "wikimedia";

    public string SourceName => "Wikimedia Commons";

    public async Task<IReadOnlyList<ProviderImageResult>> SearchAsync(ProviderSearchRequest request, CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Wikimedia search started for task {TaskItemId} query '{Query}' maxResults={MaxResults}", request.TaskItemId, request.Query, request.MaxResults);

        var client = _httpClientFactory.CreateClient(nameof(WikimediaImageMaterialProvider));
        client.BaseAddress ??= new Uri("https://commons.wikimedia.org/");
        EnsureDefaultHeaders(client, GetUserAgent());

        var searchUri = $"w/api.php?action=query&generator=search&gsrsearch={Uri.EscapeDataString(request.Query)}&gsrlimit={Math.Clamp(request.MaxResults, 1, 50)}&gsrnamespace=6&prop=imageinfo&iiprop=url|size|extmetadata&iiurlwidth=1200&format=json&origin=*";
        _logger.LogInformation("Wikimedia request URI built for task {TaskItemId}: {SearchUri}", request.TaskItemId, searchUri);

        var response = await client.GetFromJsonAsync<WikimediaSearchResponse>(searchUri, cancellationToken);

        if (response?.Query?.Pages is null || response.Query.Pages.Count == 0)
        {
            _logger.LogWarning("Wikimedia search returned no pages for task {TaskItemId} query '{Query}'", request.TaskItemId, request.Query);
            return Array.Empty<ProviderImageResult>();
        }

        _logger.LogInformation("Wikimedia search returned {PageCount} pages for task {TaskItemId} query '{Query}'", response.Query.Pages.Count, request.TaskItemId, request.Query);

        return response.Query.Pages.Values
            .Select(page => MapResult(page, request.Query))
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

        var client = _httpClientFactory.CreateClient(nameof(WikimediaImageMaterialProvider));
        EnsureDefaultHeaders(client, GetUserAgent());
        _logger.LogInformation("Wikimedia download started for asset {AssetId} to {DestinationPath}", image.AssetId, destinationPath);
        using var response = await client.GetAsync(image.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            _logger.LogWarning("Wikimedia download failed for asset {AssetId} with HTTP {StatusCode}", image.AssetId, (int)response.StatusCode);
            return DownloadResult.Failure($"Wikimedia download failed with HTTP {(int)response.StatusCode}.");
        }

        await using var sourceStream = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var fileStream = File.Create(destinationPath);
        await sourceStream.CopyToAsync(fileStream, cancellationToken);

        _logger.LogInformation("Wikimedia download completed for asset {AssetId} saved to {DestinationPath}", image.AssetId, destinationPath);
        return DownloadResult.Success(destinationPath, new FileInfo(destinationPath).Length, response.Content.Headers.ContentType?.MediaType);
    }

    private static ProviderImageResult? MapResult(WikimediaPage page, string query)
    {
        var imageInfo = page.ImageInfo?.FirstOrDefault();
        var originalUrl = imageInfo?.Url;
        var thumbUrl = imageInfo?.ThumbUrl ?? originalUrl;

        if (string.IsNullOrWhiteSpace(originalUrl) || string.IsNullOrWhiteSpace(thumbUrl))
        {
            // This is intentionally quiet at Information level; the search layer may return pages without usable media URLs.
            return null;
        }

        var metadata = imageInfo?.ExtMetadata;
        var title = page.Title ?? page.ImageInfo?.FirstOrDefault()?.DescriptionUrl ?? page.PageId.ToString();
        var author = metadata?.Artist?.Value;
        var license = metadata?.LicenseShortName?.Value;
        var licenseUrl = metadata?.LicenseUrl?.Value;
        var sourceUrl = imageInfo?.DescriptionUrl ?? originalUrl;

        return new ProviderImageResult(
            ProviderName: "wikimedia",
            AssetId: page.PageId.ToString(),
            SourceUrl: sourceUrl,
            PreviewUrl: thumbUrl,
            DownloadUrl: originalUrl,
            Title: title,
            Author: author,
            License: license,
            LicenseUrl: licenseUrl,
            AttributionText: BuildAttributionText(title, author, license, sourceUrl),
            SourceName: "Wikimedia Commons",
            Query: query,
            Width: imageInfo is not null && imageInfo.Width > 0 ? imageInfo.Width : null,
            Height: imageInfo is not null && imageInfo.Height > 0 ? imageInfo.Height : null,
            RawJson: null);
    }

    private static string BuildAttributionText(string title, string? author, string? license, string sourceUrl)
    {
        var parts = new List<string> { title };
        if (!string.IsNullOrWhiteSpace(author))
        {
            parts.Add($"by {author}");
        }

        if (!string.IsNullOrWhiteSpace(license))
        {
            parts.Add(license);
        }

        parts.Add(sourceUrl);
        return string.Join(" | ", parts);
    }

    private string GetUserAgent()
    {
        var userAgent = _configuration["WikimediaCommons:WikimediaUserAgent"];
        if (string.IsNullOrWhiteSpace(userAgent))
        {
            throw new InvalidOperationException("WikimediaUserAgent configuration is missing or empty. Please set a valid user agent string in the configuration.");
        }

        return userAgent;
    }

    private static void EnsureDefaultHeaders(HttpClient client, string userAgent)
    {
        client.DefaultRequestHeaders.UserAgent.Clear();
        client.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        client.DefaultRequestHeaders.Accept.Clear();
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        client.DefaultRequestHeaders.Referrer = new Uri("https://commons.wikimedia.org/");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Api-User-Agent", userAgent);
    }

    private sealed class WikimediaSearchResponse
    {
        [JsonPropertyName("query")]
        public WikimediaQuery? Query { get; set; }
    }

    private sealed class WikimediaQuery
    {
        [JsonPropertyName("pages")]
        public Dictionary<string, WikimediaPage>? Pages { get; set; }
    }

    private sealed class WikimediaPage
    {
        [JsonPropertyName("pageid")]
        public int PageId { get; set; }

        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("imageinfo")]
        public List<WikimediaImageInfo>? ImageInfo { get; set; }
    }

    private sealed class WikimediaImageInfo
    {
        [JsonPropertyName("url")]
        public string? Url { get; set; }

        [JsonPropertyName("width")]
        public int Width { get; set; }

        [JsonPropertyName("height")]
        public int Height { get; set; }

        [JsonPropertyName("thumburl")]
        public string? ThumbUrl { get; set; }

        [JsonPropertyName("descriptionurl")]
        public string? DescriptionUrl { get; set; }

        [JsonPropertyName("extmetadata")]
        public WikimediaExtMetadata? ExtMetadata { get; set; }
    }

    private sealed class WikimediaExtMetadata
    {
        [JsonPropertyName("Artist")]
        public WikimediaMetadataValue? Artist { get; set; }

        [JsonPropertyName("LicenseShortName")]
        public WikimediaMetadataValue? LicenseShortName { get; set; }

        [JsonPropertyName("LicenseUrl")]
        public WikimediaMetadataValue? LicenseUrl { get; set; }
    }

    private sealed class WikimediaMetadataValue
    {
        [JsonPropertyName("value")]
        public string? Value { get; set; }
    }
}

