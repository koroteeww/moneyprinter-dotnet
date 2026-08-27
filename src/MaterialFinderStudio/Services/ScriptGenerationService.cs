using System.Text.Json;
using MaterialFinderStudio.Data;
using MaterialFinderStudio.Models.Dtos;
using MaterialFinderStudio.Models.Entities;
using MaterialFinderStudio.Providers.Llm;
using MaterialFinderStudio.Providers.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace MaterialFinderStudio.Services;

public sealed class ScriptGenerationService : IScriptGenerationService
{
    private const string OperationName = "script.generate";
    private const string ProviderName = "system";

    private readonly AppDbContext _dbContext;
    private readonly ILlmClient _llmClient;
    private readonly ILlmPromptLogWriter _llmPromptLogWriter;
    private readonly IFileStorageService _fileStorageService;
    private readonly ILogger<ScriptGenerationService> _logger;

    public ScriptGenerationService(
        AppDbContext dbContext,
        ILlmClient llmClient,
        ILlmPromptLogWriter llmPromptLogWriter,
        IFileStorageService fileStorageService,
        ILogger<ScriptGenerationService> logger)
    {
        _dbContext = dbContext;
        _llmClient = llmClient;
        _llmPromptLogWriter = llmPromptLogWriter;
        _fileStorageService = fileStorageService;
        _logger = logger;
    }

    public async Task<ScriptGenerationResult?> GenerateAsync(Guid taskItemId, CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("GenerateScript started for task {TaskItemId}", taskItemId);
        var task = await _dbContext.TaskItems
            .Include(t => t.ScriptDrafts)
            .FirstOrDefaultAsync(t => t.Id == taskItemId, cancellationToken);

        if (task is null)
        {
            _logger.LogWarning("GenerateScript aborted because task {TaskItemId} was not found", taskItemId);
            return null;
        }

        var promptText = BuildPrompt(task);
        var llmResponse = await _llmClient.ExecutePromptAsync(new LlmPromptRequest(
            taskItemId,
            ProviderName,
            OperationName,
            promptText), cancellationToken);

        _logger.LogInformation("GenerateScript LLM response for task {TaskItemId}: success={Success} model={ModelName}",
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
            _logger.LogWarning("GenerateScript aborted for task {TaskItemId} because LLM call failed", taskItemId);
            return null;
        }

        var parsed = ParseResponse(llmResponse.ResponseText);
        var now = DateTime.UtcNow;
        var version = task.ScriptDrafts.Count == 0 ? 1 : task.ScriptDrafts.Max(x => x.Version) + 1;

        var scriptDraft = new ScriptDraft
        {
            Id = Guid.NewGuid(),
            TaskItemId = taskItemId,
            Version = version,
            Title = TrimToMax(parsed.Title?.Trim() ?? task.Name, 300),
            Content = parsed.Content?.Trim(),
            SourceSummary = parsed.SourceSummary?.Trim(),
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

        _dbContext.ScriptDrafts.Add(scriptDraft);
        await _dbContext.SaveChangesAsync(cancellationToken);

        var artifactJson = JsonSerializer.Serialize(parsed, new JsonSerializerOptions { WriteIndented = true });
        var artifactPath = _fileStorageService.SaveTaskArtifact(taskItemId, "script.json", artifactJson);

        _logger.LogInformation("GenerateScript finished for task {TaskItemId} version={Version} artifact={ArtifactPath}",
            taskItemId,
            scriptDraft.Version,
            artifactPath);

        return new ScriptGenerationResult
        {
            ScriptDraft = scriptDraft,
            PromptText = promptText,
            ResponseText = llmResponse.ResponseText,
            ArtifactPath = artifactPath
        };
    }

    private static string BuildPrompt(TaskItem task)
    {
        var sourceText = task.Description ?? task.Name;
        return $"You generate a concise script draft in strict JSON.\n\nTask topic: {task.Name}\n\nSource text:\n{sourceText}\n\nReturn strict JSON in this format:\n{{\"title\":\"Short title\",\"content\":\"Full script draft\",\"sourceSummary\":\"Brief summary of the source text\"}}\n\nRules:\n- Write a complete but concise draft\n- Keep the title short and descriptive\n- Keep content plain text\n- Do not include markdown fences or commentary";
    }

    private static ScriptGenerationOutput ParseResponse(string responseText)
    {
        var cleaned = ExtractJson(responseText);
        var parsed = JsonSerializer.Deserialize<ScriptGenerationOutput>(cleaned, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        });

        return parsed ?? new ScriptGenerationOutput();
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

    private static string TrimToMax(string value, int maxLength)
    {
        if (value.Length <= maxLength)
        {
            return value;
        }

        return value[..maxLength];
    }
}
