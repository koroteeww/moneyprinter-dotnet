using Xunit;

namespace MaterialFinderStudio.Tests;

/// <summary>
/// Source-scan guardrail for the logging convention introduced in Slice A7:
/// Warning means "something unexpected happened"; routine flow logs at
/// Information/Debug. This is a regression guardrail, not a style police.
/// </summary>
public sealed class LoggingConventionTests
{
    /// <summary>
    /// Allowed LogWarning occurrences per file, each one a real failure path:
    /// - TasksController.cs: model-state validation failure in UpsertSearchQuery.
    /// - ScriptGenerationService.cs: task not found abort; LLM call failed abort.
    /// TaskService.cs and SearchTermGenerationService.cs must contain zero
    /// LogWarning calls — all their routine start/response/finish lines were
    /// demoted to Information in Slice A7.
    /// </summary>
    private static readonly Dictionary<string, int> AllowedLogWarningCounts = new()
    {
        ["Controllers/TasksController.cs"] = 1,
        ["Services/TaskService.cs"] = 0,
        ["Services/SearchTermGenerationService.cs"] = 0,
        ["Services/ScriptGenerationService.cs"] = 2,
    };

    [Fact]
    public void NoLogWarningInRoutineFlowMethods()
    {
        var sourceRoot = FindSourceRoot();
        Assert.NotNull(sourceRoot);

        foreach (var (relativePath, allowedCount) in AllowedLogWarningCounts)
        {
            var fullPath = Path.Combine(sourceRoot!, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(fullPath), $"Source file not found: {fullPath}");

            var content = File.ReadAllText(fullPath);
            var actualCount = CountOccurrences(content, "LogWarning");

            Assert.True(
                actualCount <= allowedCount,
                $"{relativePath} contains {actualCount} LogWarning call(s) but at most {allowedCount} are allowed. " +
                "Routine flow must log at Information/Debug; keep LogWarning only for real failure paths.");
        }
    }

    private static string? FindSourceRoot()
    {
        // Walk up from the test bin directory until we reach the folder that
        // contains the solution file; the app sources live under src/.
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MaterialFinderStudio.sln")))
        {
            directory = directory.Parent;
        }

        return directory is null ? null : Path.Combine(directory.FullName, "src", "MaterialFinderStudio");
    }

    private static int CountOccurrences(string text, string token)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(token, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += token.Length;
        }

        return count;
    }
}
