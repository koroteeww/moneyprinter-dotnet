namespace MaterialFinderStudio.Providers.Materials;

public interface IProviderRegistry
{
    IReadOnlyCollection<IImageMaterialProvider> GetAll();

    IImageMaterialProvider? GetByName(string providerName);
}

public sealed class ProviderRegistry : IProviderRegistry
{
    private readonly IReadOnlyDictionary<string, IImageMaterialProvider> _providers;

    public ProviderRegistry(IEnumerable<IImageMaterialProvider> providers)
    {
        _providers = providers.ToDictionary(provider => provider.Name, StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyCollection<IImageMaterialProvider> GetAll() => _providers.Values.ToArray();

    public IImageMaterialProvider? GetByName(string providerName)
        => _providers.TryGetValue(providerName, out var provider) ? provider : null;
}

