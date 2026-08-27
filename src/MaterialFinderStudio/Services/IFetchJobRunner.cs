using MaterialFinderStudio.Models.Entities;

namespace MaterialFinderStudio.Services;

public interface IFetchJobRunner
{
    /// <summary>
    /// Inserts a Pending FetchJob row, saves it, then posts the job id to the
    /// in-memory queue for immediate pickup.
    /// </summary>
    Task<FetchJob> EnqueueAsync(Guid taskItemId, string kind, object? payload, CancellationToken cancellationToken = default);

    /// <summary>
    /// Re-posts all due Pending jobs from the database to the queue. Called at
    /// worker startup (restart recovery) and periodically for retry backoff.
    /// When <paramref name="recoverRunningJobs"/> is true, rows stuck in
    /// Running from a previous process are reset to Pending first.
    /// Returns the number of jobs re-posted.
    /// </summary>
    Task<int> RunPendingAsync(bool recoverRunningJobs = false, CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads the FetchJob row by id and executes one attempt. Never throws.
    /// </summary>
    Task ExecuteJobByIdAsync(Guid jobId, CancellationToken cancellationToken = default);
}
