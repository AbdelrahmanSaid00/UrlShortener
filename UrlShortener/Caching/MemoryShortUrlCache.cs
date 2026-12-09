using Microsoft.Extensions.Caching.Memory;

namespace UrlShortener.Caching;

public sealed class MemoryShortUrlCache : IShortUrlCache
{
    private const string CacheKeyPrefix = "short-url:";
    private const int LockStripeCount = 128;

    private static readonly TimeSpan FoundSlidingExpiration = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan FoundMaxAbsoluteExpiration = TimeSpan.FromHours(1);
    private static readonly TimeSpan NotFoundAbsoluteExpiration = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan ExpiredAbsoluteExpiration = TimeSpan.FromMinutes(5);

    private readonly IMemoryCache _cache;
    private readonly ILogger<MemoryShortUrlCache> _logger;
    private readonly SemaphoreSlim[] _locks;

    public MemoryShortUrlCache(IMemoryCache cache, ILogger<MemoryShortUrlCache> logger)
    {
        _cache = cache;
        _logger = logger;
        _locks = new SemaphoreSlim[LockStripeCount];
        for (int i = 0; i < LockStripeCount; i++)
        {
            _locks[i] = new SemaphoreSlim(1, 1);
        }
    }

    public async Task<CachedShortUrl> GetOrCreateAsync(
        string shortCode,
        Func<CancellationToken, Task<CachedShortUrl>> factory,
        CancellationToken cancellationToken = default)
    {
        var cacheKey = $"{CacheKeyPrefix}{shortCode}";

        if (_cache.TryGetValue(cacheKey, out CachedShortUrl? cached) && cached is not null)
        {
            _logger.LogInformation("Cache HIT for short code {ShortCode}", shortCode);
            return cached;
        }

        var stripeLock = GetLockForKey(cacheKey);
        await stripeLock.WaitAsync(cancellationToken);

        try
        {
            if (_cache.TryGetValue(cacheKey, out cached) && cached is not null)
            {
                _logger.LogInformation("Cache HIT (after lock) for short code {ShortCode}", shortCode);
                return cached;
            }

            _logger.LogInformation("Cache MISS for short code {ShortCode}", shortCode);
            var entry = await factory(cancellationToken);
            SetInternal(cacheKey, entry);
            return entry;
        }
        finally
        {
            stripeLock.Release();
        }
    }

    public Task SetAsync(
        string shortCode,
        CachedShortUrl entry,
        CancellationToken cancellationToken = default)
    {
        SetInternal($"{CacheKeyPrefix}{shortCode}", entry);
        return Task.CompletedTask;
    }

    private SemaphoreSlim GetLockForKey(string key)
    {
        var index = (uint)StringComparer.Ordinal.GetHashCode(key) % LockStripeCount;
        return _locks[index];
    }

    private void SetInternal(string cacheKey, CachedShortUrl entry)
    {
        var options = new MemoryCacheEntryOptions
        {
            Size = 1
        };

        if (!entry.Exists)
        {
            options.AbsoluteExpirationRelativeToNow = NotFoundAbsoluteExpiration;
        }
        else if (entry.ExpiresAt.HasValue && entry.ExpiresAt.Value <= DateTime.UtcNow)
        {
            options.AbsoluteExpirationRelativeToNow = ExpiredAbsoluteExpiration;
        }
        else
        {
            var now = DateTimeOffset.UtcNow;
            var maxAbs = now.Add(FoundMaxAbsoluteExpiration);

            if (entry.ExpiresAt.HasValue)
            {
                var expiresAtUtc = new DateTimeOffset(
                    DateTime.SpecifyKind(entry.ExpiresAt.Value, DateTimeKind.Utc));
                options.AbsoluteExpiration = expiresAtUtc < maxAbs ? expiresAtUtc : maxAbs;
            }
            else
            {
                options.AbsoluteExpiration = maxAbs;
            }

            options.SlidingExpiration = FoundSlidingExpiration;
        }

        _cache.Set(cacheKey, entry, options);
    }
}

