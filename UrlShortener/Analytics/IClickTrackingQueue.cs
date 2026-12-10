using System.Threading.Channels;

namespace UrlShortener.Analytics;

public interface IClickTrackingQueue
{
    bool TryEnqueue(ClickEventMessage message);

    ChannelReader<ClickEventMessage> Reader { get; }
}

