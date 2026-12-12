using Microsoft.EntityFrameworkCore;
using UrlShortener.Data;
using UrlShortener.DTOs;
using UrlShortener.Validation;

namespace UrlShortener.Services;

public sealed class UrlAnalyticsService : IUrlAnalyticsService
{
    private const int TopItemsLimit = 10;

    private readonly AppDbContext _dbContext;

    public UrlAnalyticsService(AppDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<UrlStatsResponse?> GetStatsAsync(
        string shortCode,
        CancellationToken cancellationToken = default)
    {
        if (!ShortCodeValidator.IsValid(shortCode))
        {
            return null;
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

        var totalClicks = await clicks.LongCountAsync(cancellationToken);

        if (totalClicks == 0)
        {
            return new UrlStatsResponse(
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
        }

        var uniqueVisitors = await clicks
            .Select(c => c.IpAddress)
            .Distinct()
            .LongCountAsync(cancellationToken);

        var clicksLast24Hours = await clicks
            .Where(c => c.ClickedAt >= last24Hours)
            .LongCountAsync(cancellationToken);

        var clicksLast7Days = await clicks
            .Where(c => c.ClickedAt >= last7Days)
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

        return new UrlStatsResponse(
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
    }
}

