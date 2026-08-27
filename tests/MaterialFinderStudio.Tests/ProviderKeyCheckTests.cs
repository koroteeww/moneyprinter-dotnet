using MaterialFinderStudio.Providers.Materials;
using Xunit;

namespace MaterialFinderStudio.Tests;

public class ProviderKeyCheckTests
{
    [Theory]
    [InlineData("YOUR_PEXELS_API_KEY", true)]
    [InlineData("your_pixabay_key", true)]
    [InlineData("real-key-value", false)]
    [InlineData("13867988-41a01a11afe9e262c855f23d4", false)]
    public void IsPlaceholder_DetectsPlaceholderKeysOnly(string apiKey, bool expected)
    {
        Assert.Equal(expected, ProviderKeyChecks.IsPlaceholder(apiKey));
    }
}
