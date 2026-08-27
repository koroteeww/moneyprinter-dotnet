using MaterialFinderStudio.Configuration;
using MaterialFinderStudio.Data;
using MaterialFinderStudio.Models.Dtos;
using MaterialFinderStudio.Models.Entities;
using MaterialFinderStudio.Providers.Llm;
using MaterialFinderStudio.Providers.Materials;
using MaterialFinderStudio.Providers.Storage;
using MaterialFinderStudio.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MaterialFinderStudio.Tests;

/// <summary>
/// Shared fakes and helpers for Slice A2 tests.
/// </summary>
public static class TestSupport
{
    public static SqliteConnection CreateOpenSqliteConnection()
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        return connection;
    }

    public static AppDbContext CreateDbContext(SqliteConnection connection)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;

        var context = new AppDbContext(options);
        context.Database.EnsureCreated();
        return context;
    }

    public static TaskItem CreateTaskItem()
    {
        var now = DateTime.UtcNow;
        return new TaskItem
        {
            Id = Guid.NewGuid(),
            Name = "Test task",
            Description = string.Empty,
            Status = Models.Enums.TaskStatus.Draft,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
    }
}

public sealed class FakeFfmpegRunner : MaterialFinderStudio.Providers.Video.IFfmpegRunner
{
    private readonly bool _isAvailable;
    private readonly MaterialFinderStudio.Providers.Video.FfmpegRunResult _runResult;

    public FakeFfmpegRunner(bool isAvailable = true, MaterialFinderStudio.Providers.Video.FfmpegRunResult? runResult = null)
    {
        _isAvailable = isAvailable;
        _runResult = runResult ?? new MaterialFinderStudio.Providers.Video.FfmpegRunResult(true, 0, string.Empty);
    }

    public bool IsAvailable() => _isAvailable;

    public string? VersionString => _isAvailable ? "fake-ffmpeg version 1.0" : null;

    public Task<MaterialFinderStudio.Providers.Video.FfmpegRunResult> RunAsync(
        IReadOnlyList<string> arguments,
        Action<string>? onOutput,
        CancellationToken ct)
        => Task.FromResult(_runResult);
}

public sealed class FakeFileStorageService : IFileStorageService
{
    private readonly string _root;

    public FakeFileStorageService()
    {
        _root = Path.Combine(Path.GetTempPath(), "mfs-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public string GetTaskRootPath(Guid taskId) => Path.Combine(_root, taskId.ToString("N"));

    public string EnsureTaskFolderStructure(Guid taskId)
    {
        var taskRoot = GetTaskRootPath(taskId);
        Directory.CreateDirectory(Path.Combine(taskRoot, "artifacts"));
        Directory.CreateDirectory(Path.Combine(taskRoot, "materials"));
        return taskRoot;
    }

    public string GetTaskAudioDirectory(Guid taskId) => Path.Combine(GetTaskRootPath(taskId), "audio");

    public string EnsureDirectory(string path)
    {
        Directory.CreateDirectory(path);
        return path;
    }

    public string SaveTaskArtifact(Guid taskId, string fileName, string content)
    {
        var artifactsDir = Path.Combine(GetTaskRootPath(taskId), "artifacts");
        Directory.CreateDirectory(artifactsDir);
        var path = Path.Combine(artifactsDir, fileName);
        File.WriteAllText(path, content);
        return path;
    }
}

public sealed class FakeLlmPromptLogWriter : ILlmPromptLogWriter
{
    public List<LlmPromptLog> Written { get; } = new();

    public Task<LlmPromptLog> WriteAsync(LlmPromptLog promptLog, CancellationToken cancellationToken = default)
    {
        Written.Add(promptLog);
        return Task.FromResult(promptLog);
    }
}

/// <summary>
/// Mimics the real SearchTermGenerationService contract: persists the generated
/// queries to the database and returns them in the result.
/// </summary>
public sealed class FakeSearchTermGenerationService : ISearchTermGenerationService
{
    private readonly AppDbContext _dbContext;
    private readonly int _queryCount;

    public FakeSearchTermGenerationService(AppDbContext dbContext, int queryCount = 2)
    {
        _dbContext = dbContext;
        _queryCount = queryCount;
    }

    public async Task<SearchTermGenerationResult?> GenerateAsync(Guid taskItemId, CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var queries = new List<SearchQuery>();
        for (var i = 0; i < _queryCount; i++)
        {
            var query = new SearchQuery
            {
                Id = Guid.NewGuid(),
                TaskItemId = taskItemId,
                QueryType = Models.Enums.SearchQueryType.Primary,
                Text = $"query {i}",
                SortOrder = i,
                CreatedAtUtc = now
            };
            queries.Add(query);
            _dbContext.SearchQueries.Add(query);
        }

        await _dbContext.SaveChangesAsync(cancellationToken);

        return new SearchTermGenerationResult
        {
            Queries = queries,
            PromptText = "test prompt",
            ResponseText = "test response",
            ArtifactPath = "unused"
        };
    }
}

public sealed class StubImageMaterialProvider : IImageMaterialProvider
{
    public const string ProviderName = "stubprovider";

    public string Name => ProviderName;

    public string SourceName => "Stub Source";

    public int ResultCount { get; set; } = 2;

    public List<ProviderImageResult> ReturnedResults { get; } = new();

    public List<string> DownloadedPaths { get; } = new();

    public Task<IReadOnlyList<ProviderImageResult>> SearchAsync(ProviderSearchRequest request, CancellationToken cancellationToken = default)
    {
        var results = new List<ProviderImageResult>();
        for (var i = 0; i < ResultCount; i++)
        {
            results.Add(new ProviderImageResult(
                ProviderName: Name,
                AssetId: $"asset-{i}",
                SourceUrl: $"https://example.com/{Name}/{request.Query}/{i}",
                PreviewUrl: $"https://example.com/{Name}/{request.Query}/{i}/preview",
                DownloadUrl: null,
                Title: $"Stub image {i}",
                Author: "Stub Author",
                License: "CC0",
                LicenseUrl: "https://creativecommons.org/publicdomain/zero/1.0/",
                AttributionText: $"Photo by Stub Author / Stub Source (CC0) - image {i}",
                SourceName: SourceName,
                Query: request.Query));
        }

        ReturnedResults.AddRange(results);
        return Task.FromResult<IReadOnlyList<ProviderImageResult>>(results);
    }

    public Task<DownloadResult> DownloadAsync(ProviderImageResult image, string destinationPath, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        // Write real, per-asset bytes so the test can assert the file exists on disk
        // and so each result has distinct content (no accidental content-hash dedupe).
        var content = System.Text.Encoding.UTF8.GetBytes($"stub-image-bytes-{image.AssetId}");
        File.WriteAllBytes(destinationPath, content);
        DownloadedPaths.Add(destinationPath);
        return Task.FromResult(DownloadResult.Success(destinationPath, content.LongLength, "image/png"));
    }
}

/// <summary>
/// Provider whose every download writes the exact same bytes — used to verify
/// content-hash dedupe across and within providers.
/// </summary>
public sealed class IdenticalBytesImageMaterialProvider : IImageMaterialProvider
{
    public const string DefaultProviderName = "identicalbytes";

    private static readonly byte[] Payload = [0xDE, 0xAD, 0xBE, 0xEF, 0x00, 0x42];

    private readonly string _name;

    public IdenticalBytesImageMaterialProvider(string? name = null)
    {
        _name = name ?? DefaultProviderName;
    }

    public string Name => _name;

    public string SourceName => "Identical Bytes Source";

    public int ResultCount { get; set; } = 1;

    public List<string> DownloadedPaths { get; } = [];

    public Task<IReadOnlyList<ProviderImageResult>> SearchAsync(ProviderSearchRequest request, CancellationToken cancellationToken = default)
    {
        var results = new List<ProviderImageResult>();
        for (var i = 0; i < ResultCount; i++)
        {
            results.Add(new ProviderImageResult(
                ProviderName: Name,
                AssetId: $"dup-asset-{i}",
                SourceUrl: $"https://example.com/{Name}/{request.Query}/{i}",
                PreviewUrl: $"https://example.com/{Name}/{request.Query}/{i}/preview",
                DownloadUrl: null,
                Title: $"Identical image {i}",
                Author: "Dup Author",
                License: "CC0",
                LicenseUrl: "https://creativecommons.org/publicdomain/zero/1.0/",
                AttributionText: $"Photo by Dup Author / {SourceName} (CC0) - image {i}",
                SourceName: SourceName,
                Query: request.Query));
        }

        return Task.FromResult<IReadOnlyList<ProviderImageResult>>(results);
    }

    public Task<DownloadResult> DownloadAsync(ProviderImageResult image, string destinationPath, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        File.WriteAllBytes(destinationPath, Payload);
        DownloadedPaths.Add(destinationPath);
        return Task.FromResult(DownloadResult.Success(destinationPath, Payload.LongLength, "image/png"));
    }
}

public sealed class StubProviderRegistry : IProviderRegistry
{
    private readonly IReadOnlyList<IImageMaterialProvider> _providers;

    public StubProviderRegistry(params IImageMaterialProvider[] providers)
    {
        _providers = providers;
    }

    public IReadOnlyCollection<IImageMaterialProvider> GetAll() => _providers.ToArray();

    public IImageMaterialProvider? GetByName(string providerName)
        => _providers.FirstOrDefault(p => string.Equals(p.Name, providerName, StringComparison.OrdinalIgnoreCase));
}

public sealed class NoopOrchestrator : IMaterialSearchOrchestrator
{
    public Task<bool> SearchAsync(Guid taskItemId, IReadOnlyCollection<string>? providerNames = null, CancellationToken cancellationToken = default)
        => Task.FromResult(false);
}

public static class Options
{
    public static IOptions<MaterialSearchOptions> DefaultSearch() =>
        Microsoft.Extensions.Options.Options.Create(new MaterialSearchOptions());

    public static IOptions<MaterialSearchOptions> SearchWithCap(int maxAssetsPerProviderPerTask) =>
        Microsoft.Extensions.Options.Options.Create(new MaterialSearchOptions
        {
            MaxAssetsPerProviderPerTask = maxAssetsPerProviderPerTask
        });
}

public static class Loggers
{
    public static NullLogger<T> Null<T>() where T : class => NullLogger<T>.Instance;
}
