using MaterialFinderStudio.Configuration;
using MaterialFinderStudio.Providers.Tts;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace MaterialFinderStudio.Tests;

public class TtsProviderResolverTests
{
    [Fact]
    public void ReturnsNullWhenDisabled()
    {
        var resolver = CreateResolver(options: new TtsOptions { Provider = "" }, providers: []);

        var resolved = resolver.Resolve();

        Assert.Null(resolved);
    }

    [Fact]
    public void ResolvesByNameCaseInsensitive()
    {
        var openAi = new FakeTtsProvider("OpenAI");
        var mimo = new FakeTtsProvider("MiMo");
        var resolver = CreateResolver(
            options: new TtsOptions { Provider = "openai" },
            providers: [openAi, mimo]);

        var resolved = resolver.Resolve();

        Assert.Same(openAi, resolved);
    }

    private static TtsProviderResolver CreateResolver(TtsOptions options, IEnumerable<ITtsProvider> providers)
    {
        return new TtsProviderResolver(
            providers,
            new OptionsWrapper<TtsOptions>(options),
            NullLogger<TtsProviderResolver>.Instance);
    }

    private sealed class FakeTtsProvider(string name) : ITtsProvider
    {
        public string ProviderName => name;

        public Task<TtsResult> SynthesizeAsync(TtsRequest request, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new TtsResult(false, null, null, null, "fake provider never synthesizes"));
        }
    }
}
