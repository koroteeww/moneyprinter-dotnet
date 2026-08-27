namespace MaterialFinderStudio.Configuration;

/// <summary>
/// Controls database behavior at application startup.
/// Migration at startup is opt-in via configuration; the CLI path
/// (<c>dotnet ef database update</c>) always remains available.
/// </summary>
public sealed class DatabaseOptions
{
    public const string SectionName = "Database";

    /// <summary>
    /// When true, pending EF Core migrations are applied synchronously during startup.
    /// Default in Development is on; everywhere else off (see appsettings files).
    /// </summary>
    public bool MigrateOnStartup { get; set; }
}
