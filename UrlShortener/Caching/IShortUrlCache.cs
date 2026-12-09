namespace UrlShortener.Caching;

public interface IShortUrlCache
{
    Task<CachedShortUrl> GetOrCreateAsync(
        string shortCode,
        Func<CancellationToken, Task<CachedShortUrl>> factory,
        CancellationToken cancellationToken = default);

    Task SetAsync(
        string shortCode,
        CachedShortUrl entry,
        CancellationToken cancellationToken = default);
}

