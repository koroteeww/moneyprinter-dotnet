namespace MaterialFinderStudio.Configuration;

public sealed class ProviderSearchLimitOptions
{
    public bool Enabled { get; set; } = true;

    public int MaxSearchResults { get; set; } = 10;

    public int MaxDownloads { get; set; } = 3;
}
