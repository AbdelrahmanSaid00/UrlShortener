namespace UrlShortener.Caching;

public sealed record CachedShortUrl(
    bool Exists,
    long ShortUrlId = 0,
    string? OriginalUrl = null,
    DateTime? ExpiresAt = null);

