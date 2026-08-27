namespace MaterialFinderStudio.Services;

/// <summary>License metadata of one material asset, as needed for attribution.</summary>
public sealed record AttributionAsset(
    string Title,
    string? AuthorName,
    string? LicenseType,
    string? SourceName,
    string? SourceUrl,
    string ProviderName,
    string? AttributionText);

/// <summary>An asset whose license metadata is incomplete; it is still listed but flagged.</summary>
public sealed record AttributionWarning(
    Guid AssetId,
    string Title,
    IReadOnlyList<string> MissingFields);

/// <summary>
/// Result of building the attribution list: one text block per asset (in input
/// order), the joined full text and warnings for every asset with missing
/// license/author/source fields. Incomplete assets are never silently dropped.
/// </summary>
public sealed record AttributionResult(
    IReadOnlyList<string> Blocks,
    string Text,
    IReadOnlyList<AttributionWarning> Warnings);

public interface IAttributionBuilder
{
    /// <summary>
    /// Builds one attribution block per asset in input order. Assets missing
    /// required metadata (license type, author, source name, source URL or
    /// attribution text) are included but marked inline AND reported in
    /// <see cref="AttributionResult.Warnings"/>.
    /// </summary>
    AttributionResult Build(IEnumerable<(Guid AssetId, AttributionAsset Asset)> assets);
}

public sealed class AttributionBuilder : IAttributionBuilder
{
    public AttributionResult Build(IEnumerable<(Guid AssetId, AttributionAsset Asset)> assets)
    {
        var blocks = new List<string>();
        var warnings = new List<AttributionWarning>();
        var index = 0;

        foreach (var (assetId, asset) in assets)
        {
            index++;

            var missingFields = CollectMissingFields(asset);
            if (missingFields.Count > 0)
            {
                warnings.Add(new AttributionWarning(assetId, asset.Title, missingFields));
            }

            blocks.Add(BuildBlock(index, assetId, asset, missingFields));
        }

        var text = blocks.Count == 0 ? string.Empty : string.Join(Environment.NewLine + Environment.NewLine, blocks);
        return new AttributionResult(blocks, text, warnings);
    }

    private static List<string> CollectMissingFields(AttributionAsset asset)
    {
        var missing = new List<string>();

        if (string.IsNullOrWhiteSpace(asset.LicenseType))
        {
            missing.Add("LicenseType");
        }

        if (string.IsNullOrWhiteSpace(asset.AuthorName))
        {
            missing.Add("AuthorName");
        }

        if (string.IsNullOrWhiteSpace(asset.SourceName))
        {
            missing.Add("SourceName");
        }

        if (string.IsNullOrWhiteSpace(asset.SourceUrl))
        {
            missing.Add("SourceUrl");
        }

        if (string.IsNullOrWhiteSpace(asset.AttributionText))
        {
            missing.Add("AttributionText");
        }

        return missing;
    }

    private static string BuildBlock(int index, Guid assetId, AttributionAsset asset, IReadOnlyList<string> missingFields)
    {
        var builder = new System.Text.StringBuilder();
        builder.AppendLine($"{index}. {asset.Title}");
        builder.AppendLine($"{asset.AuthorName ?? "(unknown author)"} — {asset.LicenseType ?? "(unknown license)"}");
        builder.AppendLine($"Source: {asset.SourceUrl ?? "(unknown source URL)"} ({asset.ProviderName})");

        if (!string.IsNullOrWhiteSpace(asset.AttributionText))
        {
            builder.Append(asset.AttributionText);
        }

        if (missingFields.Count > 0)
        {
            builder.AppendLine();
            builder.Append($"[INCOMPLETE METADATA — missing: {string.Join(", ", missingFields)}] (asset {assetId})");
        }

        return builder.ToString();
    }
}
