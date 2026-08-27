using MaterialFinderStudio.Configuration;
using MaterialFinderStudio.Data;
using MaterialFinderStudio.Models.Entities;
using MaterialFinderStudio.Providers.Storage;
using MaterialFinderStudio.Services;
using MaterialFinderStudio.ViewModels.Tasks;
using MaterialFinderStudio.Models.Enums;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MaterialFinderStudio.Controllers;

/// <summary>
/// Task CRUD plus script/terms/materials actions. Voiceover and video actions
/// live in VoiceoverController / VideoController (slice B8 controller split).
/// </summary>
public class TasksController : Controller
{
    private static readonly HashSet<string> AllowedImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".webp", ".gif", ".bmp"
    };

    private readonly ITaskService _taskService;
    private readonly IFetchJobRunner _fetchJobRunner;
    private readonly IFileStorageService _fileStorageService;
    private readonly AppDbContext _dbContext;
    private readonly StorageOptions _storageOptions;
    private readonly ILogger<TasksController> _logger;

    public TasksController(
        ITaskService taskService,
        IFetchJobRunner fetchJobRunner,
        IFileStorageService fileStorageService,
        AppDbContext dbContext,
        IOptions<StorageOptions> storageOptions,
        ILogger<TasksController> logger)
    {
        _taskService = taskService;
        _fetchJobRunner = fetchJobRunner;
        _fileStorageService = fileStorageService;
        _dbContext = dbContext;
        _storageOptions = storageOptions.Value;
        _logger = logger;
    }

    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        var tasks = await _taskService.GetAllAsync(cancellationToken);
        return View(tasks);
    }

    public IActionResult Create()
    {
        return View(new TaskCreateVm());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(TaskCreateVm model, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            return View(model);
        }

        var id = await _taskService.CreateAsync(model, cancellationToken);
        return RedirectToAction(nameof(Details), new { id });
    }

    public async Task<IActionResult> Details(Guid id, CancellationToken cancellationToken)
    {
        var task = await _taskService.GetByIdAsync(id, cancellationToken);
        if (task is null)
        {
            return NotFound();
        }

        _logger.LogInformation("Loaded task details for task {TaskItemId} with {SearchQueryCount} search queries, {ScriptDraftCount} script drafts, {MaterialCount} materials and {DiagnosticCount} diagnostics",
            task.Id,
            task.SearchQueries.Count,
            task.ScriptDrafts.Count,
            task.MaterialAssets.Count,
            task.Diagnostics.Count);

        return View(task);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpsertSearchQuery(Guid id, SearchQueryEditVm model, CancellationToken cancellationToken)
    {
        _logger.LogInformation("UpsertSearchQuery at Task Controller initiated for task {TaskItemId} with queryId={queryId} ", id, model.QueryId);
        if (string.IsNullOrWhiteSpace(model.Text))
        {
            ModelState.AddModelError(nameof(model.Text), "Search query text is required.");
        }

        if (model.QueryId == Guid.Empty)
        {
            return await AddSearchQueryAsync(id, model, cancellationToken);
        }

        

        if (!ModelState.IsValid)
        {
            var task = await _taskService.GetByIdAsync(id, cancellationToken);
            if (task is null)
            {
                return NotFound();
            }

            Response.StatusCode = 400;
            _logger.LogWarning("UpsertSearchQuery at Task Controller  failed validation for task {TaskItemId} with queryId={queryId}. ModelState: {@ModelState}", id, model.QueryId, ModelState);
            return View("Details", task);
        }
        
        var updated = await _taskService.UpsertSearchQueryAsync(id, model, cancellationToken);
        if (!updated)
        {
            return NotFound();
        }
        _logger.LogInformation("Upserted search query at Task Controller  end for task {TaskItemId} with queryId={queryId}", id, model.QueryId);
        return RedirectToAction(nameof(Details), new { id });
    }

    private async Task<IActionResult> AddSearchQueryAsync(Guid id, SearchQueryEditVm model, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(model.Text))
        {
            ModelState.AddModelError(nameof(model.Text), "Search query text is required.");
        }

        
        var created = await _taskService.UpsertSearchQueryAsync(id, model, cancellationToken);
        if (!created)
        {
            return NotFound();
        }

        _logger.LogInformation("Added search query at Task Controller end for task {TaskItemId}", id);
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteSearchQuery(Guid id, Guid searchQueryId, CancellationToken cancellationToken)
    {
        var deleted = await _taskService.DeleteSearchQueryAsync(id, searchQueryId, cancellationToken);
        if (!deleted)
        {
            return NotFound();
        }

        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> GenerateSearchTerms(Guid id, CancellationToken cancellationToken)
    {
        await _fetchJobRunner.EnqueueAsync(id, FetchJobKinds.GenerateSearchTerms, null, cancellationToken);
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> GenerateScript(Guid id, CancellationToken cancellationToken)
    {
        await _fetchJobRunner.EnqueueAsync(id, FetchJobKinds.GenerateScript, null, cancellationToken);
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CleanupOrphanAssets(Guid id, CancellationToken cancellationToken)
    {
        var removed = await _taskService.CleanupOrphanMaterialAssetsAsync(id, cancellationToken);
        TempData["CleanupRemoved"] = removed;
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> BackfillHashes(Guid id, CancellationToken cancellationToken)
    {
        var result = await _taskService.BackfillContentHashesAsync(id, cancellationToken);
        TempData["BackfilledHashes"] = result.HashesComputed;
        TempData["RemovedBrokenAssets"] = result.BrokenRowsRemoved;
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SearchMaterials(Guid id, string[] selectedProviders, CancellationToken cancellationToken)
    {
        var payload = new SearchMaterialsPayload(selectedProviders is { Length: > 0 } ? selectedProviders : null);
        await _fetchJobRunner.EnqueueAsync(id, FetchJobKinds.SearchMaterials, payload, cancellationToken);
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateMaterialReviewStatus(Guid id, Guid materialAssetId, string reviewStatus, CancellationToken cancellationToken)
    {
        if (!Enum.TryParse<MaterialReviewStatus>(reviewStatus, true, out var parsedReviewStatus) || parsedReviewStatus == MaterialReviewStatus.New)
        {
            return BadRequest();
        }

        var updated = await _taskService.UpdateMaterialReviewStatusAsync(id, materialAssetId, parsedReviewStatus, cancellationToken);
        if (!updated)
        {
            return NotFound();
        }

        return RedirectToAction(nameof(Details), new { id });
    }

    /// <summary>
    /// Serves a downloaded material image by asset id, for scenario scene
    /// thumbnails. Only assets owned by the task are served (another task's
    /// asset id → NotFound) and only image extensions are allowed (.mp4 etc.
    /// → BadRequest). The file name never comes from the client; it is taken
    /// from the asset row's LocalPath.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> MaterialImage(Guid id, Guid assetId, CancellationToken cancellationToken)
    {
        var asset = await _dbContext.MaterialAssets
            .AsNoTracking()
            .Where(candidate => candidate.Id == assetId && candidate.TaskItemId == id)
            .Select(candidate => new { candidate.LocalPath })
            .FirstOrDefaultAsync(cancellationToken);

        if (asset is null || string.IsNullOrWhiteSpace(asset.LocalPath))
        {
            return NotFound();
        }

        var extension = Path.GetExtension(asset.LocalPath);
        if (!AllowedImageExtensions.Contains(extension))
        {
            _logger.LogDebug(
                "Rejected material image request for task {TaskItemId}, asset {AssetId}: non-image extension {Extension}",
                id, assetId, extension);
            return BadRequest();
        }

        var fullPath = Path.GetFullPath(asset.LocalPath);
        if (!System.IO.File.Exists(fullPath))
        {
            return NotFound();
        }

        return PhysicalFile(fullPath, ContentTypeFor(fullPath), enableRangeProcessing: false);
    }

    /// <summary>
    /// Serves a downloaded material file from the task materials folder (which
    /// lives outside wwwroot). The file name is validated against path traversal
    /// before any disk access — same pattern as the Audio endpoint.
    /// </summary>
    [HttpGet]
    public IActionResult Material(Guid id, string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) ||
            fileName.Contains('/') ||
            fileName.Contains('\\') ||
            fileName.Contains(".."))
        {
            _logger.LogDebug("Rejected material file request for task {TaskItemId}: invalid file name {FileName}", id, fileName);
            return BadRequest();
        }

        var taskRoot = _fileStorageService.GetTaskRootPath(id);
        var materialsDirectory = Path.GetFullPath(Path.Combine(taskRoot, "materials"));
        var fullPath = Path.GetFullPath(Path.Combine(materialsDirectory, fileName));

        // Defense in depth: even after the character checks above, the resolved
        // path must still stay inside the task materials directory.
        if (!fullPath.StartsWith(materialsDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest();
        }

        if (!System.IO.File.Exists(fullPath))
        {
            return NotFound();
        }

        var contentType = ContentTypeFor(fullPath);
        return PhysicalFile(fullPath, contentType, enableRangeProcessing: false);
    }

    private static string ContentTypeFor(string filePath)
    {
        var extension = Path.GetExtension(filePath).ToLowerInvariant();
        return extension switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".webp" => "image/webp",
            ".gif" => "image/gif",
            ".bmp" => "image/bmp",
            ".svg" => "image/svg+xml",
            _ => "application/octet-stream"
        };
    }

}
