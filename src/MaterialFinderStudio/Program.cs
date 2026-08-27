using DotNetEnv;
using MaterialFinderStudio.BackgroundJobs;
using Serilog;
using MaterialFinderStudio.Data;
using MaterialFinderStudio.Providers.Llm;
using MaterialFinderStudio.Providers.Materials;
using MaterialFinderStudio.Providers.Materials.Coverr;
using MaterialFinderStudio.Providers.Materials.Openverse;
using MaterialFinderStudio.Providers.Materials.Pexels;
using MaterialFinderStudio.Providers.Materials.Pixabay;
using MaterialFinderStudio.Providers.Materials.Wikimedia;
using MaterialFinderStudio.Providers.Storage;
using MaterialFinderStudio.Providers.Tts;
using MaterialFinderStudio.Providers.Video;
using MaterialFinderStudio.Services;
using MaterialFinderStudio.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

// Load .env (current directory or nearest parent that has one) BEFORE the
// configuration is built, so KEY__SECTION values act as environment-variable
// overrides on top of appsettings.json.
LoadDotEnv();

// Bootstrap logger: console output is alive from the very first startup line,
// then replaced by the fully configuration-driven logger below.
Log.Logger = new LoggerConfiguration()
    .ReadFrom.Configuration(BuildBootstrapConfiguration())
    .CreateBootstrapLogger();

var builder = WebApplication.CreateBuilder(args);

// Serilog is the one and only logging pipeline; sinks and levels come from
// the "Serilog" section of appsettings.json.
builder.Host.UseSerilog((context, services, configuration) => configuration
    .ReadFrom.Configuration(context.Configuration)
    .ReadFrom.Services(services));

builder.Services.AddControllersWithViews();

builder.Services.Configure<MaterialFinderStudio.Configuration.StorageOptions>(builder.Configuration.GetSection("Storage"));
builder.Services.Configure<MaterialFinderStudio.Configuration.OpenAiOptions>(builder.Configuration.GetSection(OpenAiOptions.SectionName));
builder.Services.Configure<MaterialFinderStudio.Configuration.MaterialSearchOptions>(builder.Configuration.GetSection(MaterialSearchOptions.SectionName));
builder.Services.Configure<DatabaseOptions>(builder.Configuration.GetSection(DatabaseOptions.SectionName));
builder.Services.Configure<TtsOptions>(builder.Configuration.GetSection(TtsOptions.SectionName));
builder.Services.Configure<MiMoOptions>(builder.Configuration.GetSection(MiMoOptions.SectionName));
builder.Services.Configure<RenderOptions>(builder.Configuration.GetSection(RenderOptions.SectionName));
builder.Services.Configure<ScenarioOptions>(builder.Configuration.GetSection(ScenarioOptions.SectionName));

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("Default")));

// One named HttpClient per material provider; search and downloads share it.
// Generous timeout because provider downloads can be slow.
builder.Services.AddHttpClient(nameof(WikimediaImageMaterialProvider), client => client.Timeout = TimeSpan.FromMinutes(2));
builder.Services.AddHttpClient(nameof(OpenverseImageMaterialProvider), client => client.Timeout = TimeSpan.FromMinutes(2));
builder.Services.AddHttpClient(nameof(PexelsImageMaterialProvider), client => client.Timeout = TimeSpan.FromMinutes(2));
builder.Services.AddHttpClient(nameof(PixabayImageMaterialProvider), client => client.Timeout = TimeSpan.FromMinutes(2));
builder.Services.AddHttpClient(nameof(CoverrImageMaterialProvider), client => client.Timeout = TimeSpan.FromMinutes(2));

// MiMo TTS synthesis can be slow for long segments; bounded at 60 s per attempt.
builder.Services.AddHttpClient(nameof(MaterialFinderStudio.Providers.Tts.Mimo.MimoTtsProvider), client => client.Timeout = TimeSpan.FromSeconds(60));

builder.Services.AddSingleton<IFileStorageService, FileStorageService>();
builder.Services.AddScoped<ILlmClient, OpenAiLlmClient>();
builder.Services.AddScoped<ILlmPromptLogWriter, LlmPromptLogWriter>();
builder.Services.AddScoped<IProviderRegistry, ProviderRegistry>();

// All five image material providers are registered. Per-provider enable/disable
// flags and limits live in the MaterialSearch configuration section and are
// enforced by MaterialSearchOrchestrator.
builder.Services.AddSingleton<IImageMaterialProvider, WikimediaImageMaterialProvider>();
builder.Services.AddSingleton<IImageMaterialProvider, OpenverseImageMaterialProvider>();
builder.Services.AddSingleton<IImageMaterialProvider, PexelsImageMaterialProvider>();
builder.Services.AddSingleton<IImageMaterialProvider, PixabayImageMaterialProvider>();
builder.Services.AddSingleton<IImageMaterialProvider, CoverrImageMaterialProvider>();

// TTS providers: OpenAI (production default) and MiMo (experimental). The
// resolver returns null while Tts:Provider is empty or unmatched, so nothing
// TTS-related runs until a provider is configured.
builder.Services.AddSingleton<ITtsProvider, MaterialFinderStudio.Providers.Tts.OpenAi.OpenAiTtsProvider>();
builder.Services.AddSingleton<ITtsProvider, MaterialFinderStudio.Providers.Tts.Mimo.MimoTtsProvider>();
builder.Services.AddSingleton<ITtsProviderResolver, TtsProviderResolver>();
builder.Services.AddSingleton<IScriptSegmenter, ScriptSegmenter>();

builder.Services.AddScoped<ISearchTermGenerationService, SearchTermGenerationService>();
builder.Services.AddScoped<IVoiceoverGenerationService, VoiceoverGenerationService>();
builder.Services.AddScoped<IScenarioGenerationService, ScenarioGenerationService>();

// Pure ffmpeg command planning (B6) plus real ffmpeg process execution (B7).
// The runner is a singleton so the "ffmpeg -version" availability probe result
// is cached for the lifetime of the process.
builder.Services.AddSingleton<IFfmpegCommandPlanner, FfmpegCommandPlanner>();
builder.Services.AddSingleton<IFfmpegRunner, FfmpegProcessRunner>();
builder.Services.AddScoped<IScenarioMaterializer, ScenarioMaterializer>();
builder.Services.AddScoped<IVideoRenderService, VideoRenderService>();

// License-compliance attribution lists (slice B8): one block per used asset,
// warnings for assets with incomplete metadata.
builder.Services.AddSingleton<IAttributionBuilder, AttributionBuilder>();
builder.Services.AddScoped<IScriptGenerationService, ScriptGenerationService>();
builder.Services.AddScoped<IMaterialSearchOrchestrator, MaterialSearchOrchestrator>();
builder.Services.AddScoped<ITaskService, TaskService>();

// Persisted retryable jobs: the queue only carries FetchJob ids in memory,
// all real state lives in the fetch_jobs table. The worker performs restart
// recovery and periodic re-posting of due (retry-backoff) jobs.
builder.Services.AddSingleton<IBackgroundJobQueue, ChannelBackgroundJobQueue>();
builder.Services.AddSingleton<IFetchJobRunner, FetchJobRunner>();
builder.Services.AddHostedService<TaskBackgroundJobWorker>();

var app = builder.Build();

// One concise Information line per HTTP request.
app.UseSerilogRequestLogging();

using (var scope = app.Services.CreateScope())
{
    var dbOptions = scope.ServiceProvider.GetRequiredService<IOptions<DatabaseOptions>>().Value;

    if (dbOptions.MigrateOnStartup)
    {
        var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await dbContext.Database.MigrateAsync();
        Log.Information("Database migration applied at startup");
    }

    // Startup diagnostics: make environment and configuration visible immediately,
    // so a misconfigured flag or missing provider registration cannot hide.
    var registry = scope.ServiceProvider.GetRequiredService<IProviderRegistry>();
    var providerNames = string.Join(", ", registry.GetAll().Select(p => p.Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase));

    // One-shot ffmpeg availability probe; the result is cached in the singleton
    // runner and surfaced again as a green/red badge on the task Details page.
    var ffmpegRunner = scope.ServiceProvider.GetRequiredService<IFfmpegRunner>();
    var ffmpegStatus = ffmpegRunner.IsAvailable()
        ? $"available ({ffmpegRunner.VersionString})"
        : "NOT available (set Render:FfmpegPath)";

    Log.Information(
        "Startup: Environment={Environment}, MigrateOnStartup={MigrateOnStartup}, Providers=[{Providers}], Ffmpeg={FfmpegStatus}",
        app.Environment.EnvironmentName,
        dbOptions.MigrateOnStartup,
        providerNames,
        ffmpegStatus);
}

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseStaticFiles();

app.UseRouting();

app.UseAuthorization();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

app.Run();

static IConfiguration BuildBootstrapConfiguration()
{
    return new ConfigurationBuilder()
        .SetBasePath(Directory.GetCurrentDirectory())
        .AddJsonFile("appsettings.json", optional: false, reloadOnChange: true)
        .AddEnvironmentVariables()
        .Build();
}

static void LoadDotEnv()
{
    // Probe the current directory first (dotnet run uses the project folder),
    // then walk up towards the repository root where .env lives.
    var directory = new DirectoryInfo(Directory.GetCurrentDirectory());
    while (directory is not null && !File.Exists(Path.Combine(directory.FullName, ".env")))
    {
        directory = directory.Parent;
    }

    if (directory is not null)
    {
        Env.Load(Path.Combine(directory.FullName, ".env"));
    }
}
