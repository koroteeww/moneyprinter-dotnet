using MaterialFinderStudio.Data;
using MaterialFinderStudio.Models.Entities;

namespace MaterialFinderStudio.Providers.Llm;

public class LlmPromptLogWriter : ILlmPromptLogWriter
{
    private readonly AppDbContext _dbContext;

    public LlmPromptLogWriter(AppDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<LlmPromptLog> WriteAsync(LlmPromptLog promptLog, CancellationToken cancellationToken = default)
    {
        _dbContext.LlmPromptLogs.Add(promptLog);
        await _dbContext.SaveChangesAsync(cancellationToken);
        return promptLog;
    }
}
