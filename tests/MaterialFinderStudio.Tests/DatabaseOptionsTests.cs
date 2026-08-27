using MaterialFinderStudio.Configuration;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace MaterialFinderStudio.Tests;

public class DatabaseOptionsTests
{
    [Fact]
    public void DefaultsAreOff()
    {
        // Binding an empty configuration must leave MigrateOnStartup at its
        // safe default: no migration runs unless explicitly enabled.
        var configuration = new ConfigurationBuilder().Build();

        var options = new DatabaseOptions();
        configuration.GetSection(DatabaseOptions.SectionName).Bind(options);

        Assert.False(options.MigrateOnStartup);
    }

    [Fact]
    public void BindsFromConfiguration()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:MigrateOnStartup"] = "true"
            })
            .Build();

        var options = new DatabaseOptions();
        configuration.GetSection(DatabaseOptions.SectionName).Bind(options);

        Assert.True(options.MigrateOnStartup);
    }
}
