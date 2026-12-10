using UrlShortener.DTOs;

namespace UrlShortener.Services;

public interface IUrlAnalyticsService
{
    Task<UrlStatsResponse?> GetStatsAsync(
        string shortCode,
        CancellationToken cancellationToken = default);
}

