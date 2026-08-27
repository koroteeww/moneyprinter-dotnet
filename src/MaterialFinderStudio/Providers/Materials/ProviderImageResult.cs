namespace MaterialFinderStudio.Providers.Materials;

public sealed record ProviderImageResult(
    string ProviderName,
    string AssetId,
    string SourceUrl,
    string PreviewUrl,
    string? DownloadUrl,
    string Title,
    string? Author,
    string? License,
    string? LicenseUrl,
    string? AttributionText,
    string? SourceName,
    string? Query,
    int? Width = null,
    int? Height = null,
    string? RawJson = null);

