using MaterialFinderStudio.Models.Entities;
using MaterialFinderStudio.Providers.Storage;
using MaterialFinderStudio.Services;
using Microsoft.AspNetCore.Mvc;

namespace MaterialFinderStudio.Controllers;

/// <summary>
/// Video actions split out of TasksController (slice B8): scenario generation,
/// rendering, the render plan preview diagnostic and video file streaming /
/// download. Thin actions delegating to services only.
/// </summary>
[Route("[controller]/[action]")]
public class VideoController : Controller
{
    private static readonly HashSet<string> AllowedVideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4"
    };

    private readonly IFetchJobRunner _fetchJobRunner;
    private readonly IScenarioMaterializer _scenarioMaterializer;
    private readonly IFileStorageService _fileStorageService;
    private readonly ILogger<VideoController> _logger;

    public VideoController(
        IFetchJobRunner fetchJobRunner,
        IScenarioMaterializer scenarioMaterializer,
        IFileStorageService fileStorageService,
        ILogger<VideoController> logger)
    {
        _fetchJobRunner = fetchJobRunner;
        _scenarioMaterializer = scenarioMaterializer;
        _fileStorageService = fileStorageService;
        _logger = logger;
    }

    /// <summary>
    /// Enqueues the generate-scenario job: the LLM binds downloaded materials to
    /// voiceover segments; the strict-JSON result is validated and persisted as
    /// a VideoScenario row plus scenario.json artifact.
    /// </summary>
    [HttpPost("{id:guid}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> GenerateScenario(Guid id, CancellationToken cancellationToken)
    {
        await _fetchJobRunner.EnqueueAsync(id, FetchJobKinds.GenerateScenario, null, cancellationToken);
        return RedirectToAction(nameof(TasksController.Details), "Tasks", new { id });
    }

    /// <summary>
    /// Enqueues the render-video job: plans the ffmpeg command from the latest
    /// Valid scenario and executes ffmpeg as a real process.
    /// </summary>
    [HttpPost("{id:guid}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RenderVideo(Guid id, CancellationToken cancellationToken)
    {
        await _fetchJobRunner.EnqueueAsync(id, FetchJobKinds.RenderVideo, null, cancellationToken);
        return RedirectToAction(nameof(TasksController.Details), "Tasks", new { id });
    }

    /// <summary>
    /// Diagnostics endpoint: materializes the latest Valid scenario into planned
    /// scenes and returns the exact ffmpeg command that render execution will
    /// run — one argument per line plus a shell-pasteable command line.
    /// </summary>
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> RenderPlanPreview(Guid id, CancellationToken cancellationToken)
    {
        var outputFilePath = Path.Combine(
            _fileStorageService.GetTaskRootPath(id),
            "video",
            "output.mp4");

        var result = await _scenarioMaterializer.BuildPlanAsync(id, outputFilePath, cancellationToken);
        if (!result.Success || result.Plan is null)
        {
            Response.StatusCode = StatusCodes.Status409Conflict;
            return Content(result.Error ?? "Unknown planning failure.", "text/plain");
        }

        var builder = new System.Text.StringBuilder();
        builder.AppendLine("Shell command:");
        builder.AppendLine(result.Plan.ToCommandLine());
        builder.AppendLine();
        builder.AppendLine("Arguments (one per line, as passed to ProcessStartInfo.ArgumentList):");
        foreach (var argument in result.Plan.Arguments)
        {
            builder.AppendLine(argument);
        }

        builder.AppendLine();
        builder.AppendLine($"Total duration: {result.Plan.TotalDurationSeconds:F3}s");
        builder.AppendLine($"Output file: {result.Plan.OutputFilePath}");

        return Content(builder.ToString(), "text/plain");
    }

    /// <summary>
    /// Streams a rendered video from the task video folder (inline playback).
    /// The file name is validated against path traversal before any disk
    /// access — same guard pattern as the voiceover Audio endpoint.
    /// </summary>
    [HttpGet("{id:guid}/{fileName}")]
    public IActionResult File(Guid id, string fileName)
    {
        var resolution = ResolveVideoFile(id, fileName);
        if (resolution.Error is not null)
        {
            return resolution.Error;
        }

        return PhysicalFile(resolution.FullPath!, "video/mp4", enableRangeProcessing: true);
    }

    /// <summary>
    /// Downloads a rendered video as an attachment. Same path-validation rules
    /// as the Audio endpoint.
    /// </summary>
    [HttpGet("{id:guid}/{fileName}")]
    public IActionResult Download(Guid id, string fileName)
    {
        var resolution = ResolveVideoFile(id, fileName);
        if (resolution.Error is not null)
        {
            return resolution.Error;
        }

        return PhysicalFile(
            resolution.FullPath!,
            "video/mp4",
            fileDownloadName: fileName,
            enableRangeProcessing: true);
    }

    private (string? FullPath, IActionResult? Error) ResolveVideoFile(Guid id, string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) ||
            fileName.Contains('/') ||
            fileName.Contains('\\') ||
            fileName.Contains(".."))
        {
            _logger.LogDebug("Rejected video file request for task {TaskItemId}: invalid file name {FileName}", id, fileName);
            return (null, BadRequest());
        }

        var extension = Path.GetExtension(fileName);
        if (!AllowedVideoExtensions.Contains(extension))
        {
            _logger.LogDebug("Rejected video file request for task {TaskItemId}: non-video extension {Extension}", id, extension);
            return (null, BadRequest());
        }

        var videoDirectory = Path.GetFullPath(Path.Combine(_fileStorageService.GetTaskRootPath(id), "video"));
        var fullPath = Path.GetFullPath(Path.Combine(videoDirectory, fileName));

        // Defense in depth: even after the character checks above, the resolved
        // path must still stay inside the task video directory.
        if (!fullPath.StartsWith(videoDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            return (null, BadRequest());
        }

        if (!System.IO.File.Exists(fullPath))
        {
            return (null, NotFound());
        }

        return (fullPath, null);
    }
}
