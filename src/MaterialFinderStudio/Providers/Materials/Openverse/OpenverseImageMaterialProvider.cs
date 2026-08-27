using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MaterialFinderStudio.Providers.Storage;

namespace MaterialFinderStudio.Providers.Materials.Openverse;

public sealed class OpenverseImageMaterialProvider : IImageMaterialProvider
{
    private const string ProviderKey = "openverse";
    private const string TokenUrl = "https://api.openverse.org/v1/auth_tokens/token/";
    private const string RateLimitUrl = "https://api.openverse.org/v1/rate_limit/";
    private const string TokenCacheFileName = "openverse-token-cache.json";
    private static readonly SemaphoreSlim TokenGate = new(1, 1);
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _configuration;
    private readonly IWebHostEnvironment _environment;
    private readonly ILogger<OpenverseImageMaterialProvider> _logger;

    private static string? _cachedToken;
    private static DateTimeOffset _cachedTokenExpiresAtUtc = DateTimeOffset.MinValue;
    private static readonly JsonSerializerOptions TokenCacheSerializerOptions = new(JsonSerializerDefaults.Web);

    public OpenverseImageMaterialProvider(
        IHttpClientFactory httpClientFactory,
        IConfiguration configuration,
        IWebHostEnvironment environment,
        ILogger<OpenverseImageMaterialProvider> logger)
    {
        _httpClientFactory = httpClientFactory;
        _configuration = configuration;
        _environment = environment;
        _logger = logger;
        RestoreTokenCacheFromDisk();
    }

    public string Name => ProviderKey;

    public string SourceName => "Openverse";

    public async Task<IReadOnlyList<ProviderImageResult>> SearchAsync(ProviderSearchRequest request, CancellationToken cancellationToken = default)
    {
        var client = _httpClientFactory.CreateClient(nameof(OpenverseImageMaterialProvider));
        client.BaseAddress ??= new Uri(GetBaseUrl());

        var accessToken = await GetAccessTokenAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            _logger.LogError("Openverse is unavailable because no usable access token could be obtained.");
            return Array.Empty<ProviderImageResult>();
        }

        await RespectRateLimitAsync(client, accessToken, cancellationToken);

        using var response = await SendWithRetryAsync(
            client,
            () => CreateSearchRequest(request, accessToken),
            cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            var body = await ReadBodySafeAsync(response, cancellationToken);
            _logger.LogWarning("Openverse search failed with HTTP {StatusCode}. Response: {ResponseBody}", (int)response.StatusCode, body);
            return Array.Empty<ProviderImageResult>();
        }

        var payload = await JsonSerializer.DeserializeAsync<OpenverseSearchResponse>(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);

        if (payload?.Results is null || payload.Results.Count == 0)
        {
            return Array.Empty<ProviderImageResult>();
        }

        return payload.Results
            .Select(result => MapResult(result, request.Query))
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

        var client = _httpClientFactory.CreateClient(nameof(OpenverseImageMaterialProvider));
        using var response = await SendWithRetryAsync(
            client,
            () => CreateDownloadRequest(image.DownloadUrl),
            cancellationToken,
            HttpCompletionOption.ResponseHeadersRead);
        if (!response.IsSuccessStatusCode)
        {
            return DownloadResult.Failure($"Openverse download failed with HTTP {(int)response.StatusCode}.");
        }

        await using var sourceStream = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var fileStream = File.Create(destinationPath);
        await sourceStream.CopyToAsync(fileStream, cancellationToken);

        return DownloadResult.Success(destinationPath, new FileInfo(destinationPath).Length, response.Content.Headers.ContentType?.MediaType);
    }

    private static string BuildSearchUrl(ProviderSearchRequest request)
    {
        var query = Uri.EscapeDataString(request.Query);
        var pageSize = Math.Clamp(request.MaxResults, 1, 50);
        var page = 1;
        var licenseFilter = string.IsNullOrWhiteSpace(request.LicenseFilter)
            ? null
            : Uri.EscapeDataString(request.LicenseFilter.Trim());

        var parts = new List<string>
        {
            $"q={query}",
            "type=image",
            $"page_size={pageSize}",
            $"page={page}"
        };

        if (!string.IsNullOrWhiteSpace(licenseFilter))
        {
            parts.Add($"license={licenseFilter}");
        }

        return $"images/?{string.Join("&", parts)}";
    }

    private static string GetBaseUrl() => "https://api.openverse.org/v1/";

    private async Task RespectRateLimitAsync(HttpClient client, string accessToken, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, RateLimitUrl);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            var body = await ReadBodySafeAsync(response, cancellationToken);
            _logger.LogWarning("Openverse rate limit check failed with HTTP {StatusCode}. Response: {ResponseBody}", (int)response.StatusCode, body);
            return;
        }

        var payload = await JsonSerializer.DeserializeAsync<OpenverseRateLimitResponse>(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
        if (payload is null)
        {
            _logger.LogWarning("Openverse rate limit response could not be parsed.");
            return;
        }

        // Per-request rate-limit bookkeeping is routine flow, not a problem.
        _logger.LogDebug(
            "Openverse rate limit counters: requests_this_minute={RequestsThisMinute}, requests_today={RequestsToday}, rate_limit_model={RateLimitModel}",
            payload.RequestsThisMinute,
            payload.RequestsToday,
            payload.RateLimitModel);

        var delay = CalculateRateLimitDelay(payload);
        if (delay > TimeSpan.Zero)
        {
            _logger.LogInformation("Openverse rate limit indicates throttling is needed. Delaying next request for {Delay}.", delay);
            await Task.Delay(delay, cancellationToken);
        }
    }

    private static TimeSpan CalculateRateLimitDelay(OpenverseRateLimitResponse payload)
    {
        if (payload.RateLimitModel is null)
        {
            return TimeSpan.Zero;
        }

        var requestsThisMinute = payload.RequestsThisMinute ?? 0;
        var requestsToday = payload.RequestsToday ?? 0;

        if (requestsThisMinute <= 0 && requestsToday <= 0)
        {
            return TimeSpan.Zero;
        }

        var minuteDelay = requestsThisMinute > 0 ? TimeSpan.FromSeconds(Math.Min(60, 5 + requestsThisMinute * 2)) : TimeSpan.Zero;
        var todayDelay = requestsToday > 0 ? TimeSpan.FromSeconds(Math.Min(300, 10 + requestsToday)) : TimeSpan.Zero;

        return minuteDelay > todayDelay ? minuteDelay : todayDelay;
    }

    private async Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken)
    {
        /*
        var configuredToken = GetConfiguredToken();
        if (!string.IsNullOrWhiteSpace(configuredToken))
        {
            return configuredToken;
        }
        */
        if (!string.IsNullOrWhiteSpace(_cachedToken) && _cachedTokenExpiresAtUtc > DateTimeOffset.UtcNow.AddMinutes(10))
        {
            return _cachedToken;
        }

        var clientId = GetConfigurationValue("ClientId");
        var clientSecret = GetConfigurationValue("ClientSecret");

        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret)
            || ProviderKeyChecks.IsPlaceholder(clientId) || ProviderKeyChecks.IsPlaceholder(clientSecret))
        {
            _logger.LogError("Openverse is unavailable because ClientId/ClientSecret are not configured.");
            return null;
        }

        await TokenGate.WaitAsync(cancellationToken);
        try
        {
            if (!string.IsNullOrWhiteSpace(_cachedToken) && _cachedTokenExpiresAtUtc > DateTimeOffset.UtcNow.AddMinutes(5))
            {
                return _cachedToken;
            }

            var client = _httpClientFactory.CreateClient(nameof(OpenverseImageMaterialProvider));
            using var request = new HttpRequestMessage(HttpMethod.Post, TokenUrl)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = clientId,
                    ["client_secret"] = clientSecret,
                    ["grant_type"] = "client_credentials"
                })
            };

            using var response = await client.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var body = await ReadBodySafeAsync(response, cancellationToken);
                _logger.LogWarning("Openverse token request failed with HTTP {StatusCode}. Response: {ResponseBody}", (int)response.StatusCode, body);
                return null;
            }

            var payload = await JsonSerializer.DeserializeAsync<OpenverseTokenResponse>(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            if (string.IsNullOrWhiteSpace(payload?.AccessToken))
            {
                _logger.LogWarning("Openverse token response did not contain an access token.");
                return null;
            }

            var expiresIn = payload.ExpiresIn > 0 ? payload.ExpiresIn : 36000;
            _cachedToken = payload.AccessToken.Trim();
            _cachedTokenExpiresAtUtc = DateTimeOffset.UtcNow.AddSeconds(expiresIn);
            PersistTokenCacheToDisk();
            return _cachedToken;
        }
        finally
        {
            TokenGate.Release();
        }
    }

    private string? GetConfiguredToken()
    {
        var apiKey = GetConfigurationValue("ApiKey");
        if (string.IsNullOrWhiteSpace(apiKey) || ProviderKeyChecks.IsPlaceholder(apiKey))
        {
            return null;
        }

        return apiKey.Trim();
    }

    private string? GetConfigurationValue(string key)
        => _configuration[$"Openverse:{key}"] ?? _configuration[$"openverse:{key}"];

    private static HttpRequestMessage CreateSearchRequest(ProviderSearchRequest request, string token)
    {
        var message = new HttpRequestMessage(HttpMethod.Get, BuildSearchUrl(request));
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return message;
    }

    private static HttpRequestMessage CreateDownloadRequest(string downloadUrl)
    {
        var message = new HttpRequestMessage(HttpMethod.Get, downloadUrl);
        return message;
    }

    private async Task<HttpResponseMessage> SendWithRetryAsync(HttpClient client, Func<HttpRequestMessage> requestFactory, CancellationToken cancellationToken, HttpCompletionOption completionOption = HttpCompletionOption.ResponseContentRead)
    {
        const int maxAttempts = 3;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            using var request = requestFactory();
            var response = await client.SendAsync(request, completionOption, cancellationToken);

            if ((int)response.StatusCode != 429)
            {
                return response;
            }

            var delay = GetRetryDelay(response, attempt);
            _logger.LogWarning("Openverse returned HTTP 429 on attempt {Attempt}/{MaxAttempts}. Retrying after {Delay}.", attempt, maxAttempts, delay);

            if (attempt == maxAttempts)
            {
                return response;
            }

            response.Dispose();
            await Task.Delay(delay, cancellationToken);
        }

        throw new InvalidOperationException("Retry loop unexpectedly exited.");
    }

    private static TimeSpan GetRetryDelay(HttpResponseMessage response, int attempt)
    {
        if (response.Headers.RetryAfter?.Delta is TimeSpan retryAfterDelta && retryAfterDelta > TimeSpan.Zero)
        {
            return retryAfterDelta;
        }

        if (response.Headers.RetryAfter?.Date is DateTimeOffset retryAfterDate)
        {
            var delta = retryAfterDate - DateTimeOffset.UtcNow;
            if (delta > TimeSpan.Zero)
            {
                return delta;
            }
        }

        var seconds = Math.Min(30, (int)Math.Pow(2, attempt + 1));
        return TimeSpan.FromSeconds(seconds);
    }

    private void RestoreTokenCacheFromDisk()
    {
        var cacheFilePath = GetTokenCacheFilePath();
        if (!File.Exists(cacheFilePath))
        {
            return;
        }

        try
        {
            var json = File.ReadAllText(cacheFilePath, Encoding.UTF8);
            var cache = JsonSerializer.Deserialize<OpenverseTokenCacheEntry>(json, TokenCacheSerializerOptions);

            if (string.IsNullOrWhiteSpace(cache?.CachedToken) || cache.CachedTokenExpiresAtUtc <= DateTimeOffset.UtcNow)
            {
                return;
            }

            _cachedToken = cache.CachedToken.Trim();
            _cachedTokenExpiresAtUtc = cache.CachedTokenExpiresAtUtc;
            _logger.LogInformation("Restored Openverse token cache from {CacheFilePath}.", cacheFilePath);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to restore Openverse token cache from {CacheFilePath}.", cacheFilePath);
        }
    }

    private void PersistTokenCacheToDisk()
    {
        if (string.IsNullOrWhiteSpace(_cachedToken) || _cachedTokenExpiresAtUtc <= DateTimeOffset.UtcNow)
        {
            return;
        }

        var cacheFilePath = GetTokenCacheFilePath();

        try
        {
            var cacheDirectory = Path.GetDirectoryName(cacheFilePath);
            if (!string.IsNullOrWhiteSpace(cacheDirectory))
            {
                Directory.CreateDirectory(cacheDirectory);
            }

            var payload = new OpenverseTokenCacheEntry
            {
                CachedToken = _cachedToken,
                CachedTokenExpiresAtUtc = _cachedTokenExpiresAtUtc
            };

            var json = JsonSerializer.Serialize(payload, TokenCacheSerializerOptions);
            File.WriteAllText(cacheFilePath, json, Encoding.UTF8);
            _logger.LogInformation("Persisted Openverse token cache to {CacheFilePath}.", cacheFilePath);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to persist Openverse token cache to {CacheFilePath}.", cacheFilePath);
        }
    }

    private string GetTokenCacheFilePath()
    {
        var storageRoot = Path.GetFullPath(Path.Combine(_environment.ContentRootPath, "storage"));
        return Path.Combine(storageRoot, "providers", ProviderKey, TokenCacheFileName);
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

    private static ProviderImageResult? MapResult(OpenverseResult result, string query)
    {
        var previewUrl = FirstNonEmpty(result.ThumbnailUrl, result.Url);
        var downloadUrl = FirstNonEmpty(result.Url, result.ForeignLandingUrl);
        var sourceUrl = FirstNonEmpty(result.ForeignLandingUrl, result.Url);

        if (string.IsNullOrWhiteSpace(previewUrl) || string.IsNullOrWhiteSpace(downloadUrl) || string.IsNullOrWhiteSpace(sourceUrl))
        {
            return null;
        }

        var title = result.Title ?? result.Creator ?? result.Id ?? sourceUrl;
        var sourceName = string.IsNullOrWhiteSpace(result.Provider) ? "Openverse" : $"Openverse ({result.Provider})";
        var attribution = BuildAttributionText(title, result.Creator, result.License, sourceName, sourceUrl);

        return new ProviderImageResult(
            ProviderName: "openverse",
            AssetId: result.Id ?? sourceUrl,
            SourceUrl: sourceUrl,
            PreviewUrl: previewUrl,
            DownloadUrl: downloadUrl,
            Title: title,
            Author: result.Creator,
            License: result.License,
            LicenseUrl: result.LicenseUrl,
            AttributionText: attribution,
            SourceName: sourceName,
            Query: query,
            Width: result.Width > 0 ? result.Width : null,
            Height: result.Height > 0 ? result.Height : null,
            RawJson: null);
    }

    private static string? FirstNonEmpty(params string?[] values)
        => values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

    private static string BuildAttributionText(string title, string? creator, string? license, string sourceName, string sourceUrl)
    {
        var parts = new List<string> { title, sourceName };

        if (!string.IsNullOrWhiteSpace(creator))
        {
            parts.Add($"by {creator}");
        }

        if (!string.IsNullOrWhiteSpace(license))
        {
            parts.Add(license);
        }

        parts.Add(sourceUrl);
        return string.Join(" | ", parts);
    }

    private sealed class OpenverseSearchResponse
    {
        [JsonPropertyName("results")]
        public List<OpenverseResult>? Results { get; set; }
    }

    private sealed class OpenverseRateLimitResponse
    {
        [JsonPropertyName("requests_this_minute")]
        public int? RequestsThisMinute { get; set; }

        [JsonPropertyName("requests_today")]
        public int? RequestsToday { get; set; }

        [JsonPropertyName("rate_limit_model")]
        public string? RateLimitModel { get; set; }
    }

    private sealed class OpenverseTokenResponse
    {
        [JsonPropertyName("access_token")]
        public string? AccessToken { get; set; }

        [JsonPropertyName("expires_in")]
        public int ExpiresIn { get; set; }
    }

    private sealed class OpenverseTokenCacheEntry
    {
        [JsonPropertyName("cached_token")]
        public string? CachedToken { get; set; }

        [JsonPropertyName("cached_token_expires_at_utc")]
        public DateTimeOffset CachedTokenExpiresAtUtc { get; set; }
    }

    private sealed class OpenverseResult
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("width")]
        public int Width { get; set; }

        [JsonPropertyName("height")]
        public int Height { get; set; }

        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("creator")]
        public string? Creator { get; set; }

        [JsonPropertyName("license")]
        public string? License { get; set; }

        [JsonPropertyName("license_url")]
        public string? LicenseUrl { get; set; }

        [JsonPropertyName("url")]
        public string? Url { get; set; }

        [JsonPropertyName("thumbnail")]
        public string? ThumbnailUrl { get; set; }

        [JsonPropertyName("foreign_landing_url")]
        public string? ForeignLandingUrl { get; set; }

        [JsonPropertyName("provider")]
        public string? Provider { get; set; }
    }
}
