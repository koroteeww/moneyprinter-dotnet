using System.Threading.Channels;

namespace MaterialFinderStudio.BackgroundJobs;

public sealed class ChannelBackgroundJobQueue : IBackgroundJobQueue
{
    private readonly Channel<BackgroundJobWorkItem> _channel = Channel.CreateUnbounded<BackgroundJobWorkItem>(new UnboundedChannelOptions
    {
        SingleReader = false,
        SingleWriter = false
    });

    public ValueTask QueueAsync(BackgroundJobWorkItem request, CancellationToken cancellationToken = default)
        => _channel.Writer.WriteAsync(request, cancellationToken);

    public ValueTask<BackgroundJobWorkItem> DequeueAsync(CancellationToken cancellationToken = default)
        => _channel.Reader.ReadAsync(cancellationToken);
}
