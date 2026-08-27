namespace MaterialFinderStudio.Providers.Materials;

public sealed record ProviderSearchRequest(
    Guid TaskItemId,
    string Query,
    int MaxResults,
    string? Culture = null,
    string? LicenseFilter = null,
    int? MinWidth = null,
    int? MinHeight = null);

