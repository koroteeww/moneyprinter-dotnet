using MaterialFinderStudio.Services;
using Xunit;

namespace MaterialFinderStudio.Tests;

public class AttributionBuilderTests
{
    private static (Guid AssetId, AttributionAsset Asset) CompleteAsset(
        string title = "Sunset over harbor",
        string author = "Jane Doe",
        string license = "CC BY-SA 4.0",
        string sourceName = "Wikimedia Commons",
        string sourceUrl = "https://commons.wikimedia.org/wiki/File:Sunset.jpg",
        string provider = "wikimedia",
        string attributionText = "Photo by Jane Doe / Wikimedia Commons, CC BY-SA 4.0")
        => (Guid.NewGuid(), new AttributionAsset(title, author, license, sourceName, sourceUrl, provider, attributionText));

    [Fact]
    public void IncludesAllFieldsPerAsset()
    {
        var asset = CompleteAsset();
        var builder = new AttributionBuilder();

        var result = builder.Build([asset]);

        var expected =
            $"1. Sunset over harbor{Environment.NewLine}" +
            $"Jane Doe — CC BY-SA 4.0{Environment.NewLine}" +
            $"Source: https://commons.wikimedia.org/wiki/File:Sunset.jpg (wikimedia){Environment.NewLine}" +
            "Photo by Jane Doe / Wikimedia Commons, CC BY-SA 4.0";

        Assert.Single(result.Blocks);
        Assert.Equal(expected, result.Blocks[0]);
        Assert.Equal(expected, result.Text);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void FlagsIncompleteAssets()
    {
        var complete = CompleteAsset();
        var incomplete = (Guid.NewGuid(), new AttributionAsset(
            Title: "Mystery photo",
            AuthorName: null,
            LicenseType: null,
            SourceName: null,
            SourceUrl: null,
            ProviderName: "openverse",
            AttributionText: null));

        var result = new AttributionBuilder().Build([complete, incomplete]);

        // The incomplete asset is still listed — never silently dropped.
        Assert.Equal(2, result.Blocks.Count);
        Assert.Contains("Mystery photo", result.Blocks[1]);
        Assert.Contains("[INCOMPLETE METADATA", result.Blocks[1]);

        var warning = Assert.Single(result.Warnings);
        Assert.Equal(incomplete.Item1, warning.AssetId);
        Assert.Equal("Mystery photo", warning.Title);
        Assert.Contains("LicenseType", warning.MissingFields);
        Assert.Contains("AuthorName", warning.MissingFields);
        Assert.Contains("SourceName", warning.MissingFields);
        Assert.Contains("SourceUrl", warning.MissingFields);
        Assert.Contains("AttributionText", warning.MissingFields);
    }

    [Fact]
    public void EmptyInputProducesEmptyResult()
    {
        var result = new AttributionBuilder().Build([]);

        Assert.Empty(result.Blocks);
        Assert.Empty(result.Warnings);
        Assert.Equal(string.Empty, result.Text);
    }
}
