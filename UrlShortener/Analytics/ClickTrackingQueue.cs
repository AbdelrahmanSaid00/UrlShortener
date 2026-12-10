using System.Threading.Channels;

namespace UrlShortener.Analytics;

public sealed class ClickTrackingQueue : IClickTrackingQueue
{
    private const int QueueCapacity = 10_000;

    private readonly Channel<ClickEventMessage> _channel;

    public ClickTrackingQueue()
    {
        _channel = Channel.CreateBounded<ClickEventMessage>(
            new BoundedChannelOptions(QueueCapacity)
            {
                FullMode = BoundedChannelFullMode.DropWrite,
                SingleReader = true,
                SingleWriter = false
            });
    }

    public ChannelReader<ClickEventMessage> Reader => _channel.Reader;

    public bool TryEnqueue(ClickEventMessage message)
    {
        return _channel.Writer.TryWrite(message);
    }
}

