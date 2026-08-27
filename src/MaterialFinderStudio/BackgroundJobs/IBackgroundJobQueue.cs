namespace MaterialFinderStudio.BackgroundJobs;

public interface IBackgroundJobQueue
{
    ValueTask QueueAsync(BackgroundJobWorkItem request, CancellationToken cancellationToken = default);

    ValueTask<BackgroundJobWorkItem> DequeueAsync(CancellationToken cancellationToken = default);
}

