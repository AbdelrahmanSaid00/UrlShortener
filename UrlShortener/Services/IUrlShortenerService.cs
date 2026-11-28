using UrlShortener.DTOs;

namespace UrlShortener.Services;

public interface IUrlShortenerService
{
    Task<ShortUrlResponse> CreateShortUrlAsync(
        string originalUrl,
        string baseUrl,
        CancellationToken cancellationToken = default);

    Task<string?> GetOriginalUrlAsync(
        string shortCode,
        CancellationToken cancellationToken = default);
}

