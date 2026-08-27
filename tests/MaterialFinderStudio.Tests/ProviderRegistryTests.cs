using MaterialFinderStudio.Providers.Materials;
using Xunit;

namespace MaterialFinderStudio.Tests;

public class ProviderRegistryTests
{
    private sealed class FakeProvider : IImageMaterialProvider
    {
        public FakeProvider(string name) => Name = name;

        public string Name { get; }

        public string SourceName => Name;

        public Task<IReadOnlyList<ProviderImageResult>> SearchAsync(ProviderSearchRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<ProviderImageResult>>(Array.Empty<ProviderImageResult>());

        public Task<DownloadResult> DownloadAsync(ProviderImageResult image, string destinationPath, CancellationToken cancellationToken = default)
            => Task.FromResult(DownloadResult.Failure("not implemented in fake"));
    }

    private static IImageMaterialProvider[] FiveFakes() =>
    [
        new FakeProvider("wikimedia"),
        new FakeProvider("openverse"),
        new FakeProvider("pexels"),
        new FakeProvider("pixabay"),
        new FakeProvider("coverr")
    ];

    [Fact]
    public void GetAll_ReturnsAllRegisteredProviders()
    {
        var registry = new ProviderRegistry(FiveFakes());

        Assert.Equal(5, registry.GetAll().Count);
    }

    [Fact]
    public void GetByName_IsCaseInsensitive()
    {
        var registry = new ProviderRegistry(FiveFakes());

        Assert.Equal("pexels", registry.GetByName("PEXELS")?.Name);
        Assert.Equal("wikimedia", registry.GetByName("Wikimedia")?.Name);
    }

    [Fact]
    public void GetByName_ReturnsNullForUnknownName()
    {
        var registry = new ProviderRegistry(FiveFakes());

        Assert.Null(registry.GetByName("does-not-exist"));
    }
}
