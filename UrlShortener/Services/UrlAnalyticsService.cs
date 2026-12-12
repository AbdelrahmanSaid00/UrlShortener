using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using UrlShortener.Data;
using UrlShortener.DTOs;
using UrlShortener.Validation;

namespace UrlShortener.Services;

public sealed class UrlAnalyticsService : IUrlAnalyticsService
{
    private const int TopItemsLimit = 10;
    private const string StatsCacheKeyPrefix = "url-stats:";
    private static readonly TimeSpan StatsCacheTtl = TimeSpan.FromSeconds(30);

    private readonly AppDbContext _dbContext;
    private readonly IMemoryCache _cache;

    public UrlAnalyticsService(AppDbContext dbContext, IMemoryCache cache)
    {
        _dbContext = dbContext;
        _cache = cache;
    }

    public async Task<UrlStatsResponse?> GetStatsAsync(
        string shortCode,
        CancellationToken cancellationToken = default)
    {
        if (!ShortCodeValidator.IsValid(shortCode))
        {
            return null;
        }

        var cacheKey = $"{StatsCacheKeyPrefix}{shortCode}";
        if (_cache.TryGetValue(cacheKey, out UrlStatsResponse? cachedStats) && cachedStats is not null)
        {
            return cachedStats;
        }

        var url = await _dbContext.ShortUrls
            .AsNoTracking()
            .Where(u => u.ShortCode == shortCode)
            .Select(u => new
            {
                u.Id,
                u.ShortCode,
                u.OriginalUrl,
                u.CreatedAt,
                u.ExpiresAt
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (url is null)
        {
            return null;
        }

        var now = DateTime.UtcNow;
        var isExpired = url.ExpiresAt.HasValue && url.ExpiresAt.Value <= now;
        var last24Hours = now.AddHours(-24);
        var last7Days = now.AddDays(-7);

        var clicks = _dbContext.ClickEvents
            .AsNoTracking()
            .Where(c => c.ShortUrlId == url.Id);

        var counts = await clicks
            .GroupBy(_ => 1)
            .Select(g => new
            {
                TotalClicks = g.LongCount(),
                ClicksLast24Hours = g.LongCount(c => c.ClickedAt >= last24Hours),
                ClicksLast7Days = g.LongCount(c => c.ClickedAt >= last7Days)
            })
            .FirstOrDefaultAsync(cancellationToken);

        var totalClicks = counts?.TotalClicks ?? 0;

        if (totalClicks == 0)
        {
            var emptyResponse = new UrlStatsResponse(
                ShortCode: url.ShortCode,
                OriginalUrl: url.OriginalUrl,
                CreatedAt: url.CreatedAt,
                ExpiresAt: url.ExpiresAt,
                IsExpired: isExpired,
                TotalClicks: 0,
                UniqueVisitors: 0,
                ClicksLast24Hours: 0,
                ClicksLast7Days: 0,
                TopDevices: Array.Empty<StatCountItem>(),
                TopBrowsers: Array.Empty<StatCountItem>(),
                TopReferers: Array.Empty<StatCountItem>(),
                DailyClicks: Array.Empty<DailyClickItem>());

            CacheStats(cacheKey, emptyResponse);
            return emptyResponse;
        }

        var clicksLast24Hours = counts!.ClicksLast24Hours;
        var clicksLast7Days = counts.ClicksLast7Days;

        var uniqueVisitors = await clicks
            .Select(c => c.IpAddress)
            .Distinct()
            .LongCountAsync(cancellationToken);

        var rawTopDevices = await clicks
            .GroupBy(c => c.DeviceType)
            .Select(g => new { Name = g.Key, Count = g.LongCount() })
            .OrderByDescending(x => x.Count)
            .Take(TopItemsLimit)
            .ToListAsync(cancellationToken);

        var topDevices = rawTopDevices
            .Select(x => new StatCountItem(x.Name, x.Count))
            .ToList();

        var rawTopBrowsers = await clicks
            .GroupBy(c => c.Browser)
            .Select(g => new { Name = g.Key, Count = g.LongCount() })
            .OrderByDescending(x => x.Count)
            .Take(TopItemsLimit)
            .ToListAsync(cancellationToken);

        var topBrowsers = rawTopBrowsers
            .Select(x => new StatCountItem(x.Name, x.Count))
            .ToList();

        var rawTopReferers = await clicks
            .GroupBy(c => c.Referer ?? "Direct")
            .Select(g => new { Name = g.Key, Count = g.LongCount() })
            .OrderByDescending(x => x.Count)
            .Take(TopItemsLimit)
            .ToListAsync(cancellationToken);

        var topReferers = rawTopReferers
            .Select(x => new StatCountItem(x.Name, x.Count))
            .ToList();

        var rawDailyClicks = await clicks
            .Where(c => c.ClickedAt >= last7Days)
            .GroupBy(c => c.ClickedAt.Date)
            .Select(g => new { Date = g.Key, Count = g.LongCount() })
            .OrderBy(x => x.Date)
            .ToListAsync(cancellationToken);

        var dailyClicks = rawDailyClicks
            .Select(x => new DailyClickItem(DateOnly.FromDateTime(x.Date), x.Count))
            .ToList();

        var response = new UrlStatsResponse(
            ShortCode: url.ShortCode,
            OriginalUrl: url.OriginalUrl,
            CreatedAt: url.CreatedAt,
            ExpiresAt: url.ExpiresAt,
            IsExpired: isExpired,
            TotalClicks: totalClicks,
            UniqueVisitors: uniqueVisitors,
            ClicksLast24Hours: clicksLast24Hours,
            ClicksLast7Days: clicksLast7Days,
            TopDevices: topDevices,
            TopBrowsers: topBrowsers,
            TopReferers: topReferers,
            DailyClicks: dailyClicks);

        CacheStats(cacheKey, response);
        return response;
    }

    private void CacheStats(string cacheKey, UrlStatsResponse response)
    {
        _cache.Set(
            cacheKey,
            response,
            new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = StatsCacheTtl,
                Size = 1
            });
    }
}

