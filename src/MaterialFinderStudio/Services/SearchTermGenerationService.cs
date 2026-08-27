using System.Text;
using System.Text.Json;
using MaterialFinderStudio.Data;
using MaterialFinderStudio.Models.Dtos;
using MaterialFinderStudio.Models.Entities;
using MaterialFinderStudio.Models.Enums;
using MaterialFinderStudio.Providers.Llm;
using MaterialFinderStudio.Providers.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace MaterialFinderStudio.Services;

public sealed class SearchTermGenerationService : ISearchTermGenerationService
{
    private const string OperationName = "search-terms.generate";
    private const string ProviderName = "system";

    private readonly AppDbContext _dbContext;
    private readonly ILlmClient _llmClient;
    private readonly ILlmPromptLogWriter _llmPromptLogWriter;
    private readonly IFileStorageService _fileStorageService;
    private readonly ILogger<SearchTermGenerationService> _logger;

    public SearchTermGenerationService(
        AppDbContext dbContext,
        ILlmClient llmClient,
        ILlmPromptLogWriter llmPromptLogWriter,
        IFileStorageService fileStorageService,
        ILogger<SearchTermGenerationService> logger)
    {
        _dbContext = dbContext;
        _llmClient = llmClient;
        _llmPromptLogWriter = llmPromptLogWriter;
        _fileStorageService = fileStorageService;
        _logger = logger;
    }

    public async Task<SearchTermGenerationResult?> GenerateAsync(Guid taskItemId, CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("GenerateSearchTerms started for task {TaskItemId}", taskItemId);
        var task = await _dbContext.TaskItems
            .FirstOrDefaultAsync(t => t.Id == taskItemId, cancellationToken);

        if (task is null)
        {
            return null;
        }

        var promptText = BuildPrompt(task);
        var llmResponse = await _llmClient.ExecutePromptAsync(new LlmPromptRequest(
            taskItemId,
            ProviderName,
            OperationName,
            promptText), cancellationToken);

        _logger.LogInformation("GenerateSearchTerms LLM response for task {TaskItemId}: success={Success} model={ModelName}",
            taskItemId,
            llmResponse.IsSuccess,
            llmResponse.ModelName ?? "-");

        await _llmPromptLogWriter.WriteAsync(new LlmPromptLog
        {
            Id = Guid.NewGuid(),
            TaskItemId = taskItemId,
            ProviderName = ProviderName,
            OperationName = OperationName,
            PromptText = promptText,
            ResponseText = llmResponse.ResponseText,
            ModelName = llmResponse.ModelName,
            IsSuccess = llmResponse.IsSuccess,
            ErrorMessage = llmResponse.ErrorMessage,
            CreatedAtUtc = DateTime.UtcNow
        }, cancellationToken);

        if (!llmResponse.IsSuccess || string.IsNullOrWhiteSpace(llmResponse.ResponseText))
        {
            return null;
        }

        var parsed = ParseResponse(llmResponse.ResponseText);
        var now = DateTime.UtcNow;
        var queries = new List<SearchQuery>();

        foreach (var item in parsed.Queries.Select((query, index) => new { query, index }))
        {
            if (string.IsNullOrWhiteSpace(item.query.Text))
            {
                continue;
            }

            var queryType = ParseQueryType(item.query.QueryType);
            var searchQuery = new SearchQuery
            {
                Id = Guid.NewGuid(),
                TaskItemId = taskItemId,
                QueryType = queryType,
                Text = TrimToMax(item.query.Text.Trim(), 500),
                SortOrder = item.index + 1,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };

            _dbContext.SearchQueries.Add(searchQuery);
            queries.Add(searchQuery);
        }

        await _dbContext.SaveChangesAsync(cancellationToken);

        var artifactJson = JsonSerializer.Serialize(parsed, new JsonSerializerOptions { WriteIndented = true });
        var artifactPath = _fileStorageService.SaveTaskArtifact(taskItemId, "search-terms.json", artifactJson);

        _logger.LogInformation("GenerateSearchTerms finished for task {TaskItemId} queryCount={QueryCount} artifact={ArtifactPath}",
            taskItemId,
            queries.Count,
            artifactPath);

        return new SearchTermGenerationResult
        {
            Queries = queries,
            PromptText = promptText,
            ResponseText = llmResponse.ResponseText,
            ArtifactPath = artifactPath
        };
    }

    private static string BuildPrompt(TaskItem task)
    {
        var scriptText = task.Description ?? task.Name;
        return $"You generate image-oriented search terms for stock and editorial image discovery.\n\nTask topic: {task.Name}\n\nScript or description:\n{scriptText}\n\nReturn strict JSON in this format:\n{{\"queries\":[{{\"text\":\"term\",\"queryType\":\"Primary\"}}]}}\n\nRules:\n- Provide 8 to 12 concise search terms\n- Focus on visual concepts, objects, people, places, moods, and scenes\n- Avoid duplicates\n- Keep each term short and directly searchable";
    }

    private static SearchTermGenerationOutput ParseResponse(string responseText)
    {
        var cleaned = ExtractJson(responseText);
        var parsed = JsonSerializer.Deserialize<SearchTermGenerationOutput>(cleaned, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        });

        return parsed ?? new SearchTermGenerationOutput();
    }

    private static string ExtractJson(string text)
    {
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            throw new InvalidOperationException("LLM response did not contain valid JSON.");
        }

        return text[start..(end + 1)];
    }

    private static SearchQueryType ParseQueryType(string? queryType)
    {
        if (Enum.TryParse<SearchQueryType>(queryType, true, out var parsed))
        {
            return parsed;
        }

        return SearchQueryType.Primary;
    }

    private static string TrimToMax(string value, int maxLength)
    {
        if (value.Length <= maxLength)
        {
            return value;
        }

        return value[..maxLength];
    }
}
