using DotNetEnv;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;

namespace MaterialFinderStudio.Data;

public class AppDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var optionsBuilder = new DbContextOptionsBuilder<AppDbContext>();

        var configuration = new ConfigurationBuilder()
            .SetBasePath(Directory.GetCurrentDirectory())
            .AddJsonFile("appsettings.json", optional: false, reloadOnChange: false)
            .AddInMemoryCollection(LoadDotEnvOverrides())
            .AddEnvironmentVariables()
            .Build();

        var connectionString = configuration.GetConnectionString("Default");

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("Connection string 'Default' was not found in appsettings.json or the environment (.env).");
        }

        optionsBuilder.UseNpgsql(connectionString);
        return new AppDbContext(optionsBuilder.Options);
    }

    /// <summary>
    /// Loads the nearest .env file (project folder or any parent, mirroring
    /// Program.cs) so design-time migrations resolve ConnectionStrings__Default
    /// without hardcoding anything.
    /// </summary>
    private static Dictionary<string, string?> LoadDotEnvOverrides()
    {
        var directory = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, ".env")))
        {
            directory = directory.Parent;
        }

        if (directory is null)
        {
            return new Dictionary<string, string?>();
        }

        // Env.Load also sets process environment variables, which the
        // AddEnvironmentVariables() layer below picks up.
        Env.Load(Path.Combine(directory.FullName, ".env"));
        return new Dictionary<string, string?>();
    }
}
