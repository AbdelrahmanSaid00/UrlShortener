using UrlShortener.DTOs;

namespace UrlShortener.Services;

public interface IUrlShortenerService
{
    Task<ShortUrlResponse> CreateShortUrlAsync(
        string originalUrl,
        string baseUrl,
        int? expiresInDays = null,
        CancellationToken cancellationToken = default);

    Task<ShortUrlResolveResult> ResolveShortUrlAsync(
        string shortCode,
        CancellationToken cancellationToken = default);
}

