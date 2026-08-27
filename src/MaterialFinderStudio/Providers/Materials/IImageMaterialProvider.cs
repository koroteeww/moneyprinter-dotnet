namespace MaterialFinderStudio.Providers.Materials;

public interface IImageMaterialProvider
{
    string Name { get; }

    string SourceName { get; }

    Task<IReadOnlyList<ProviderImageResult>> SearchAsync(ProviderSearchRequest request, CancellationToken cancellationToken = default);

    Task<DownloadResult> DownloadAsync(ProviderImageResult image, string destinationPath, CancellationToken cancellationToken = default);
}

