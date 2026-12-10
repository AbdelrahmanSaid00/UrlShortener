namespace UrlShortener.Analytics;

public sealed record ClickEventMessage(
    long ShortUrlId,
    DateTime ClickedAt,
    string? IpAddress,
    string? UserAgent,
    string? Referer);

