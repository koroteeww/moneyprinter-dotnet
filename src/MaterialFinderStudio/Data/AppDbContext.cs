using MaterialFinderStudio.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace MaterialFinderStudio.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
    {
    }

    public DbSet<TaskItem> TaskItems => Set<TaskItem>();
    public DbSet<ScriptDraft> ScriptDrafts => Set<ScriptDraft>();
    public DbSet<SearchQuery> SearchQueries => Set<SearchQuery>();
    public DbSet<ProviderSearchRun> ProviderSearchRuns => Set<ProviderSearchRun>();
    public DbSet<MaterialAsset> MaterialAssets => Set<MaterialAsset>();
    public DbSet<LlmPromptLog> LlmPromptLogs => Set<LlmPromptLog>();
    public DbSet<FetchJob> FetchJobs => Set<FetchJob>();
    public DbSet<VoiceoverSegment> VoiceoverSegments => Set<VoiceoverSegment>();
    public DbSet<VideoScenario> VideoScenarios => Set<VideoScenario>();
    public DbSet<VideoRender> VideoRenders => Set<VideoRender>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
    }
}
