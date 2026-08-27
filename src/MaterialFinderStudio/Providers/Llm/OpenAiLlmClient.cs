using MaterialFinderStudio.Configuration;
using Microsoft.Extensions.Options;
using OpenAI;
using OpenAI.Chat;
using Microsoft.Extensions.Logging;

namespace MaterialFinderStudio.Providers.Llm;

public class OpenAiLlmClient : ILlmClient
{
    private readonly OpenAiOptions _options;
    private readonly OpenAIClient _client;
    private readonly ILogger<OpenAiLlmClient> _logger;

    public OpenAiLlmClient(IOptions<OpenAiOptions> options, ILogger<OpenAiLlmClient> logger)
    {
        _options = options.Value;
        _logger = logger;
        _client = new OpenAIClient(_options.ApiKey);
    }

    public async Task<LlmResponse> ExecutePromptAsync(LlmPromptRequest request, CancellationToken cancellationToken = default)
    {
        var modelName = string.IsNullOrWhiteSpace(request.ModelName) ? _options.DefaultModel : request.ModelName;
        _logger.LogInformation("OpenAI prompt started for task {TaskItemId} operation {OperationName} model {ModelName} promptLength={PromptLength}",
            request.TaskItemId,
            request.OperationName,
            modelName,
            request.PromptText?.Length ?? 0);

        try
        {
            var chatClient = _client.GetChatClient(modelName);
            var completion = await chatClient.CompleteChatAsync(
                new[] { new UserChatMessage(request.PromptText) },
                cancellationToken: cancellationToken);
            var responseText = completion.Value.Content[0].Text;
            _logger.LogInformation("OpenAI prompt completed for task {TaskItemId} operation {OperationName} model {ModelName} responseLength={ResponseLength}",
                request.TaskItemId,
                request.OperationName,
                modelName,
                responseText?.Length ?? 0);
            return new LlmResponse(true, responseText, modelName, null);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "OpenAI prompt failed for task {TaskItemId} operation {OperationName} model {ModelName}",
                request.TaskItemId,
                request.OperationName,
                modelName);
            return new LlmResponse(false, null, modelName, ex.Message);
        }
    }
}
