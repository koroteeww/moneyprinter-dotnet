namespace MaterialFinderStudio.Services;

/// <summary>
/// Outcome of <see cref="ITaskService.BackfillContentHashesAsync"/>: how many
/// SHA-256 hashes were computed from existing files and how many broken rows
/// (null hash + missing file) were removed.
/// </summary>
public readonly record struct ContentHashBackfillResult(int HashesComputed, int BrokenRowsRemoved);
