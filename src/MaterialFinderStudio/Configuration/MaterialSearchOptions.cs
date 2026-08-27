namespace MaterialFinderStudio.Configuration;

public sealed class MaterialSearchOptions
{
    public const string SectionName = "MaterialSearch";

    public int MaxResultsPerQuery { get; set; } = 10;

    public int MaxDownloadsPerProviderQuery { get; set; } = 3;

    /// <summary>Maximum downloaded assets one provider may contribute to a single task. Further provider runs for the task are skipped.</summary>
    public int MaxAssetsPerProviderPerTask { get; set; } = 10;

    public int? MinWidth { get; set; }

    public int? MinHeight { get; set; }

    public ProviderSearchLimitOptions Wikimedia { get; set; } = new();

    public ProviderSearchLimitOptions Openverse { get; set; } = new();

    public ProviderSearchLimitOptions Pexels { get; set; } = new();

    public ProviderSearchLimitOptions Pixabay { get; set; } = new();

    public ProviderSearchLimitOptions Coverr { get; set; } = new();
}
