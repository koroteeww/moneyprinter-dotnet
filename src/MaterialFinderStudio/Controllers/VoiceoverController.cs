using MaterialFinderStudio.Configuration;
using MaterialFinderStudio.Models.Entities;
using MaterialFinderStudio.Providers.Storage;
using MaterialFinderStudio.Providers.Tts;
using MaterialFinderStudio.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace MaterialFinderStudio.Controllers;

/// <summary>
/// Voiceover actions split out of TasksController (slice B8): generate /
/// regenerate voiceover, per-segment regenerate, segment audio streaming and
/// the TTS self-test diagnostic. Thin actions delegating to services only.
/// </summary>
[Route("[controller]/[action]")]
public class VoiceoverController : Controller
{
    private readonly IFetchJobRunner _fetchJobRunner;
    private readonly IVoiceoverGenerationService _voiceoverGenerationService;
    private readonly ITtsProviderResolver _ttsProviderResolver;
    private readonly IFileStorageService _fileStorageService;
    private readonly TtsOptions _ttsOptions;
    private readonly ILogger<VoiceoverController> _logger;

    public VoiceoverController(
        IFetchJobRunner fetchJobRunner,
        IVoiceoverGenerationService voiceoverGenerationService,
        ITtsProviderResolver ttsProviderResolver,
        IFileStorageService fileStorageService,
        IOptions<TtsOptions> ttsOptions,
        ILogger<VoiceoverController> logger)
    {
        _fetchJobRunner = fetchJobRunner;
        _voiceoverGenerationService = voiceoverGenerationService;
        _ttsProviderResolver = ttsProviderResolver;
        _fileStorageService = fileStorageService;
        _ttsOptions = ttsOptions.Value;
        _logger = logger;
    }

    /// <summary>
    /// Enqueues a resumable generate-voiceover job. With force=true every
    /// existing segment is reset to Pending and re-synthesized.
    /// </summary>
    [HttpPost("{id:guid}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> GenerateVoiceover(Guid id, bool force = false, CancellationToken cancellationToken = default)
    {
        await _fetchJobRunner.EnqueueAsync(id, FetchJobKinds.GenerateVoiceover, new GenerateVoiceoverPayload(force), cancellationToken);
        return RedirectToAction(nameof(TasksController.Details), "Tasks", new { id });
    }

    /// <summary>
    /// Resets one segment to Pending and enqueues the resumable
    /// generate-voiceover job, which re-synthesizes only pending segments.
    /// </summary>
    [HttpPost("{id:guid}/{segmentId:guid}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RegenerateSegment(Guid id, Guid segmentId, CancellationToken cancellationToken)
    {
        var reset = await _voiceoverGenerationService.ResetSegmentAsync(id, segmentId, cancellationToken);
        if (!reset)
        {
            return NotFound();
        }

        await _fetchJobRunner.EnqueueAsync(id, FetchJobKinds.GenerateVoiceover, new GenerateVoiceoverPayload(false), cancellationToken);
        return RedirectToAction(nameof(TasksController.Details), "Tasks", new { id });
    }

    /// <summary>
    /// Serves a synthesized voiceover segment from the task audio folder
    /// (which lives outside wwwroot). The file name is validated against
    /// path traversal before any disk access.
    /// </summary>
    [HttpGet("{id:guid}/{fileName}")]
    public IActionResult Audio(Guid id, string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) ||
            fileName.Contains('/') ||
            fileName.Contains('\\') ||
            fileName.Contains(".."))
        {
            _logger.LogDebug("Rejected audio file request for task {TaskItemId}: invalid file name {FileName}", id, fileName);
            return BadRequest();
        }

        var audioDirectory = Path.GetFullPath(_fileStorageService.GetTaskAudioDirectory(id));
        var fullPath = Path.GetFullPath(Path.Combine(audioDirectory, fileName));

        // Defense in depth: even after the character checks above, the resolved
        // path must still stay inside the task audio directory.
        if (!fullPath.StartsWith(audioDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest();
        }

        if (!System.IO.File.Exists(fullPath))
        {
            return NotFound();
        }

        return PhysicalFile(fullPath, "audio/mpeg", enableRangeProcessing: true);
    }

    /// <summary>
    /// Diagnostics endpoint: synthesizes the given text with the configured TTS
    /// provider, saves the MP3 under the task audio folder and returns duration +
    /// file path as JSON.
    /// </summary>
    [HttpPost("{id:guid}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> TtsSelfTest(Guid id, string? text, CancellationToken cancellationToken)
    {
        var provider = _ttsProviderResolver.Resolve();
        if (provider is null)
        {
            return StatusCode(503, new { error = "No TTS provider is configured (Tts:Provider is empty or unmatched)." });
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return BadRequest(new { error = "Query parameter 'text' is required." });
        }

        var outputDirectory = _fileStorageService.GetTaskAudioDirectory(id);
        Directory.CreateDirectory(outputDirectory);

        var outputFilePath = Path.Combine(
            outputDirectory,
            $"tts-selftest-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}.mp3");

        var request = new TtsRequest(id, text, _ttsOptions.Voice, outputFilePath);
        var result = await provider.SynthesizeAsync(request, cancellationToken);

        if (!result.IsSuccess)
        {
            return StatusCode(502, new { error = result.ErrorMessage, provider = provider.ProviderName });
        }

        return Ok(new
        {
            provider = provider.ProviderName,
            model = result.ModelName,
            voice = _ttsOptions.Voice,
            durationSeconds = result.DurationSeconds,
            filePath = result.AudioFilePath
        });
    }
}
