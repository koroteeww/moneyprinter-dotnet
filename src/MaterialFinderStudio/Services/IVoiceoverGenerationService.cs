namespace MaterialFinderStudio.Services;

/// <summary>
/// Summary of one voiceover generation run over a task's latest script draft.
/// </summary>
public sealed record VoiceoverGenerationResult(
    bool Success,
    string? ErrorMessage,
    int SynthesizedCount,
    int SkippedCount,
    int FailedCount,
    double TotalDurationSeconds);

public interface IVoiceoverGenerationService
{
    /// <summary>
    /// Segments the latest script draft of the task and synthesizes every
    /// pending segment through the resolved TTS provider. Idempotent and
    /// resumable: unchanged synthesized segments are skipped, failed/pending
    /// ones are retried. When <paramref name="force"/> is true every segment
    /// is reset to Pending and re-synthesized.
    /// </summary>
    Task<VoiceoverGenerationResult> GenerateAsync(Guid taskItemId, bool force = false, CancellationToken cancellationToken = default);

    /// <summary>
    /// Resets one owned voiceover segment to Pending (clearing its audio file,
    /// duration, provider/model metadata and error) so the next resumable
    /// generate-voiceover run re-synthesizes only it. Returns false when the
    /// segment does not belong to the task.
    /// </summary>
    Task<bool> ResetSegmentAsync(Guid taskItemId, Guid segmentId, CancellationToken cancellationToken = default);
}
