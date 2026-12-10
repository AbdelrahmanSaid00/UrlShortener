namespace UrlShortener.DTOs;

public enum ShortUrlResolveStatus
{
    Found, NotFound, Expired
}

public sealed record ShortUrlResolveResult(
    ShortUrlResolveStatus Status,
    long? ShortUrlId = null,
    string? OriginalUrl = null)
{
    public static ShortUrlResolveResult NotFound { get; } = new(ShortUrlResolveStatus.NotFound);

    public static ShortUrlResolveResult Expired { get; } = new(ShortUrlResolveStatus.Expired);

    public static ShortUrlResolveResult Found(long shortUrlId, string originalUrl) =>
        new(ShortUrlResolveStatus.Found, shortUrlId, originalUrl);
}

