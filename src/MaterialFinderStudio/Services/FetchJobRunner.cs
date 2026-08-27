using System.Text.Json;
using MaterialFinderStudio.BackgroundJobs;
using MaterialFinderStudio.Data;
using MaterialFinderStudio.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace MaterialFinderStudio.Services;

public class FetchJobRunner : IFetchJobRunner
{
    private static readonly JsonSerializerOptions PayloadJsonOptions = new(JsonSerializerDefaults.Web);

    // Base delay for the exponential retry backoff: 30s * 2^Attempts.
    private const int RetryBackoffBaseSeconds = 30;

    private const int MaxErrorLength = 4000;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IBackgroundJobQueue _jobQueue;
    private readonly ILogger<FetchJobRunner> _logger;

    public FetchJobRunner(IServiceScopeFactory scopeFactory, IBackgroundJobQueue jobQueue, ILogger<FetchJobRunner> logger)
    {
        _scopeFactory = scopeFactory;
        _jobQueue = jobQueue;
        _logger = logger;
    }

    public async Task<FetchJob> EnqueueAsync(Guid taskItemId, string kind, object? payload, CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var job = new FetchJob
        {
            Id = Guid.NewGuid(),
            TaskItemId = taskItemId,
            Kind = kind,
            PayloadJson = payload is null ? "{}" : JsonSerializer.Serialize(payload, PayloadJsonOptions),
            Status = FetchJob.StatusPending,
            MaxAttempts = 3,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            RunAfterUtc = now
        };

        using var scope = _scopeFactory.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        dbContext.FetchJobs.Add(job);
        await dbContext.SaveChangesAsync(cancellationToken);

        await _jobQueue.QueueAsync(new BackgroundJobWorkItem(job.Id), cancellationToken);
        _logger.LogInformation("Enqueued fetch job {JobId} kind {Kind} for task {TaskItemId}", job.Id, kind, taskItemId);
        return job;
    }

    public async Task<int> RunPendingAsync(bool recoverRunningJobs = false, CancellationToken cancellationToken = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        if (recoverRunningJobs)
        {
            // Rows stuck in Running belong to a previous process that died
            // mid-execution; reset them so restart recovery picks them up.
            var stuck = await dbContext.FetchJobs
                .Where(job => job.Status == FetchJob.StatusRunning)
                .ToListAsync(cancellationToken);

            if (stuck.Count > 0)
            {
                var now = DateTime.UtcNow;
                foreach (var job in stuck)
                {
                    job.Status = FetchJob.StatusPending;
                    job.RunAfterUtc = now;
                    job.UpdatedAtUtc = now;
                }

                await dbContext.SaveChangesAsync(cancellationToken);
                _logger.LogWarning("Reset {StuckCount} fetch job(s) left in Running state by a previous run", stuck.Count);
            }
        }

        var dueIds = await dbContext.FetchJobs
            .AsNoTracking()
            .Where(job => job.Status == FetchJob.StatusPending && job.RunAfterUtc <= DateTime.UtcNow)
            .OrderBy(job => job.CreatedAtUtc)
            .Select(job => job.Id)
            .ToListAsync(cancellationToken);

        foreach (var jobId in dueIds)
        {
            await _jobQueue.QueueAsync(new BackgroundJobWorkItem(jobId), cancellationToken);
        }

        if (dueIds.Count > 0)
        {
            _logger.LogInformation("Re-posted {DueCount} due fetch job(s) from the database", dueIds.Count);
        }

        return dueIds.Count;
    }

    public async Task ExecuteJobByIdAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        // Atomic claim: only the caller whose UPDATE ... WHERE status='Pending'
        // matches may execute the attempt. Duplicate queue deliveries (immediate
        // enqueue + periodic due-job re-post) are skipped instead of re-run.
        if (!await TryClaimAsync(jobId, dbContext, cancellationToken))
        {
            _logger.LogInformation(
                "Fetch job {JobId} not claimable (not Pending — already claimed, done or failed); skipping execution",
                jobId);
            return;
        }

        var job = await dbContext.FetchJobs.FirstAsync(candidate => candidate.Id == jobId, cancellationToken);
        await ExecuteCoreAsync(job, dbContext, scope.ServiceProvider, alreadyClaimed: true, cancellationToken);
    }

    /// <summary>
    /// Atomically claims a Pending job by flipping it to Running in a single
    /// UPDATE ... WHERE statement. Returns false when another caller already
    /// claimed (or finished) the job — the caller must then skip execution.
    /// </summary>
    internal async Task<bool> TryClaimAsync(Guid jobId, AppDbContext dbContext, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var claimed = await dbContext.FetchJobs
            .Where(job => job.Id == jobId && job.Status == FetchJob.StatusPending)
            .ExecuteUpdateAsync(update => update
                .SetProperty(job => job.Status, FetchJob.StatusRunning)
                .SetProperty(job => job.StartedAtUtc, now)
                .SetProperty(job => job.Attempts, job => job.Attempts + 1)
                .SetProperty(job => job.UpdatedAtUtc, now),
                cancellationToken);

        return claimed > 0;
    }

    /// <summary>
    /// Runs one attempt of the job against the given DbContext. Never throws.
    /// When <paramref name="alreadyClaimed"/> is true the status/attempts/started
    /// bookkeeping was done by <see cref="TryClaimAsync"/> and is not repeated.
    /// </summary>
    internal async Task ExecuteCoreAsync(FetchJob job, AppDbContext dbContext, IServiceProvider scopedServices, bool alreadyClaimed = false, CancellationToken cancellationToken = default)
    {
        if (!alreadyClaimed)
        {
            var claimedAt = DateTime.UtcNow;
            job.Status = FetchJob.StatusRunning;
            job.StartedAtUtc = claimedAt;
            job.Attempts++;
            job.UpdatedAtUtc = claimedAt;
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        _logger.LogInformation("Fetch job {JobId} kind {Kind} attempt {Attempt}/{MaxAttempts} started",
            job.Id, job.Kind, job.Attempts, job.MaxAttempts);

        try
        {
            await DispatchAsync(job, scopedServices, cancellationToken);

            var finishedAt = DateTime.UtcNow;
            job.Status = FetchJob.StatusSucceeded;
            job.FinishedAtUtc = finishedAt;
            job.LastError = null;
            job.UpdatedAtUtc = finishedAt;
            await dbContext.SaveChangesAsync(cancellationToken);

            _logger.LogInformation("Fetch job {JobId} kind {Kind} succeeded after {Attempt} attempt(s)", job.Id, job.Kind, job.Attempts);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // App shutting down mid-run: put the job back to Pending so restart
            // recovery re-runs it. Do not count this as a failure.
            var now = DateTime.UtcNow;
            job.Status = FetchJob.StatusPending;
            job.RunAfterUtc = now;
            job.UpdatedAtUtc = now;
            await dbContext.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            var failedAt = DateTime.UtcNow;
            job.LastError = DescribeError(ex);

            // Permanent errors (e.g. an unknown job kind) can never succeed on
            // retry, so they fail the row immediately.
            if (ex is FetchJobPermanentException || job.Attempts >= job.MaxAttempts)
            {
                job.Status = FetchJob.StatusFailed;
                job.FinishedAtUtc = failedAt;
                job.UpdatedAtUtc = failedAt;
                _logger.LogError(ex, "Fetch job {JobId} kind {Kind} permanently failed after {Attempts} attempt(s)", job.Id, job.Kind, job.Attempts);
            }
            else
            {
                var runAfter = failedAt.AddSeconds(RetryBackoffBaseSeconds * Math.Pow(2, job.Attempts));
                job.Status = FetchJob.StatusPending;
                job.RunAfterUtc = runAfter;
                job.UpdatedAtUtc = failedAt;
                _logger.LogWarning(ex, "Fetch job {JobId} kind {Kind} attempt {Attempt}/{MaxAttempts} failed; retrying after {RunAfter:u}",
                    job.Id, job.Kind, job.Attempts, job.MaxAttempts, runAfter);
            }

            await dbContext.SaveChangesAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// Dispatches the job to the real work by kind. Throws on failure so
    /// <see cref="ExecuteCoreAsync"/> can apply the retry policy; an unknown
    /// kind throws immediately and therefore fails the job, never the worker.
    /// </summary>
    protected virtual async Task DispatchAsync(FetchJob job, IServiceProvider scopedServices, CancellationToken cancellationToken)
    {
        switch (job.Kind)
        {
            case FetchJobKinds.GenerateScript:
                await scopedServices.GetRequiredService<IScriptGenerationService>().GenerateAsync(job.TaskItemId, cancellationToken);
                break;

            case FetchJobKinds.GenerateSearchTerms:
                await scopedServices.GetRequiredService<ISearchTermGenerationService>().GenerateAsync(job.TaskItemId, cancellationToken);
                break;

            case FetchJobKinds.SearchMaterials:
                var payload = DeserializeSearchMaterialsPayload(job.PayloadJson);
                await scopedServices.GetRequiredService<IMaterialSearchOrchestrator>()
                    .SearchAsync(job.TaskItemId, payload.ProviderNames, cancellationToken);
                break;

            case FetchJobKinds.GenerateVoiceover:
                var voiceoverPayload = DeserializeGenerateVoiceoverPayload(job.PayloadJson);
                var voiceoverResult = await scopedServices.GetRequiredService<IVoiceoverGenerationService>()
                    .GenerateAsync(job.TaskItemId, voiceoverPayload.Force, cancellationToken);

                if (!voiceoverResult.Success)
                {
                    // Configuration/script problems can never succeed on retry.
                    throw new FetchJobPermanentException(voiceoverResult.ErrorMessage ?? "Voiceover generation failed.");
                }
                break;

            case FetchJobKinds.GenerateScenario:
                var scenarioResult = await scopedServices.GetRequiredService<IScenarioGenerationService>()
                    .GenerateAsync(job.TaskItemId, cancellationToken);

                if (!scenarioResult.Success)
                {
                    // Missing prerequisites or validation failures can never
                    // succeed on retry; the Invalid row keeps the details.
                    throw new FetchJobPermanentException(
                        $"{scenarioResult.ErrorMessage ?? "Scenario generation failed."}"
                        + (string.IsNullOrWhiteSpace(scenarioResult.ValidationErrors)
                            ? string.Empty
                            : $"{Environment.NewLine}{scenarioResult.ValidationErrors}"));
                }
                break;

            case FetchJobKinds.RenderVideo:
                var renderResult = await scopedServices.GetRequiredService<IVideoRenderService>()
                    .RenderAsync(job.TaskItemId, cancellationToken);

                if (!renderResult.Success)
                {
                    // A failed render (bad scenario, missing ffmpeg, ffmpeg error)
                    // can never succeed on retry; the VideoRender row keeps the
                    // stderr tail, the job row keeps a short pointer to it.
                    throw new FetchJobPermanentException(
                        $"Video render failed ({renderResult.VideoRenderId})."
                        + (string.IsNullOrWhiteSpace(renderResult.ErrorMessage)
                            ? string.Empty
                            : $"{Environment.NewLine}{renderResult.ErrorMessage}"));
                }
                break;

            default:
                throw new FetchJobPermanentException($"Unknown fetch job kind '{job.Kind}' for job {job.Id}.");
        }
    }

    private static SearchMaterialsPayload DeserializeSearchMaterialsPayload(string payloadJson)
    {
        if (string.IsNullOrWhiteSpace(payloadJson))
        {
            return new SearchMaterialsPayload(null);
        }

        try
        {
            return JsonSerializer.Deserialize<SearchMaterialsPayload>(payloadJson, PayloadJsonOptions)
                   ?? new SearchMaterialsPayload(null);
        }
        catch (JsonException)
        {
            return new SearchMaterialsPayload(null);
        }
    }

    private static GenerateVoiceoverPayload DeserializeGenerateVoiceoverPayload(string payloadJson)
    {
        if (string.IsNullOrWhiteSpace(payloadJson))
        {
            return new GenerateVoiceoverPayload(false);
        }

        try
        {
            return JsonSerializer.Deserialize<GenerateVoiceoverPayload>(payloadJson, PayloadJsonOptions)
                   ?? new GenerateVoiceoverPayload(false);
        }
        catch (JsonException)
        {
            return new GenerateVoiceoverPayload(false);
        }
    }

    private static string DescribeError(Exception ex)
    {
        var message = string.IsNullOrWhiteSpace(ex.Message) ? ex.ToString() : ex.Message;
        var described = $"{ex.GetType().Name}: {message}";
        return described.Length <= MaxErrorLength ? described : described[..MaxErrorLength];
    }
}

/// <summary>Payload for search-materials jobs.</summary>
public sealed record SearchMaterialsPayload(IReadOnlyList<string>? ProviderNames);

/// <summary>Payload for generate-voiceover jobs.</summary>
public sealed record GenerateVoiceoverPayload(bool Force);

/// <summary>
/// Marks a job failure as permanent: the row goes straight to Failed without
/// consuming retry attempts, because re-running can never succeed.
/// </summary>
public sealed class FetchJobPermanentException : Exception
{
    public FetchJobPermanentException(string message) : base(message)
    {
    }
}
