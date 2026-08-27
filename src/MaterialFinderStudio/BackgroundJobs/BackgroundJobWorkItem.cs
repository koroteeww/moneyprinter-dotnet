namespace MaterialFinderStudio.BackgroundJobs;

/// <summary>
/// In-memory trigger carrying only the persisted FetchJob id; all real job
/// data lives in the fetch_jobs database row.
/// </summary>
public sealed record BackgroundJobWorkItem(Guid JobId);
