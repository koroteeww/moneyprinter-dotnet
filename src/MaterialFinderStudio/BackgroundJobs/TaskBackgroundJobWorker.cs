using MaterialFinderStudio.Services;

namespace MaterialFinderStudio.BackgroundJobs;

/// <summary>
/// Single sequential background worker. Dequeues persisted FetchJob ids from
/// the in-memory queue, executes them via IFetchJobRunner (which owns the
/// retry/backoff policy), and periodically re-posts due jobs so retries with
/// backoff and restart recovery actually run.
/// </summary>
public sealed class TaskBackgroundJobWorker : BackgroundService
{
    private static readonly TimeSpan DueJobPollInterval = TimeSpan.FromSeconds(15);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IBackgroundJobQueue _jobQueue;
    private readonly ILogger<TaskBackgroundJobWorker> _logger;

    public TaskBackgroundJobWorker(IServiceScopeFactory scopeFactory, IBackgroundJobQueue jobQueue, ILogger<TaskBackgroundJobWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _jobQueue = jobQueue;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Restart recovery: reset rows stuck in Running by a previous process
        // and re-post every due Pending row from the database.
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var runner = scope.ServiceProvider.GetRequiredService<IFetchJobRunner>();
            await runner.RunPendingAsync(recoverRunningJobs: true, cancellationToken: stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Fetch job restart recovery failed; continuing with normal operation");
        }

        var poller = PollDueJobsAsync(stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            BackgroundJobWorkItem workItem;
            try
            {
                workItem = await _jobQueue.DequeueAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            try
            {
                using var scope = _scopeFactory.CreateScope();
                var runner = scope.ServiceProvider.GetRequiredService<IFetchJobRunner>();
                await runner.ExecuteJobByIdAsync(workItem.JobId, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // The runner never throws for job failures; this guards against
                // infrastructure errors so one bad job cannot kill the worker.
                _logger.LogError(ex, "Unexpected error while executing fetch job {JobId}", workItem.JobId);
            }
        }

        await poller;
    }

    /// <summary>
    /// Periodically re-posts due Pending jobs (retry backoff elapsed) to the
    /// queue, because retried jobs are not queued immediately on failure.
    /// </summary>
    private async Task PollDueJobsAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(DueJobPollInterval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            try
            {
                using var scope = _scopeFactory.CreateScope();
                var runner = scope.ServiceProvider.GetRequiredService<IFetchJobRunner>();
                await runner.RunPendingAsync(recoverRunningJobs: false, cancellationToken: stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Periodic fetch job polling failed");
            }
        }
    }
}
