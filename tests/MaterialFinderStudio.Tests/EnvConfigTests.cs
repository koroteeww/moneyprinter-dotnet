using DotNetEnv;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace MaterialFinderStudio.Tests;

public class EnvConfigTests : IDisposable
{
    private readonly string _tempDirectory;

    public EnvConfigTests()
    {
        _tempDirectory = Path.Combine(Path.GetTempPath(), "mfs-env-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDirectory);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
        catch (IOException)
        {
            // best-effort cleanup of the temp folder
        }
    }

    [Fact]
    public void EnvLoad_SetsProcessEnvironmentVariables()
    {
        var uniqueKey = $"TESTENV__{Guid.NewGuid():N}";
        var envFilePath = Path.Combine(_tempDirectory, ".env");
        File.WriteAllLines(envFilePath, [$"{uniqueKey}=slice-a1-check"]);

        Env.Load(envFilePath);

        Assert.Equal("slice-a1-check", Environment.GetEnvironmentVariable(uniqueKey));
    }

    [Fact]
    public void DoubleUnderscoreConvention_MapsToColonConfigKeys()
    {
        // This is the convention used by .env + Program.cs: Pexels__ApiKey must
        // be readable as configuration key "Pexels:ApiKey".
        Environment.SetEnvironmentVariable("MFS_TEST_Pexels__ApiKey", "env-key-value");

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Pexels:ApiKey"] = "appsettings-value"
            })
            .AddEnvironmentVariables("MFS_TEST_")
            .Build();

        Assert.Equal("env-key-value", configuration["Pexels:ApiKey"]);
    }
}
