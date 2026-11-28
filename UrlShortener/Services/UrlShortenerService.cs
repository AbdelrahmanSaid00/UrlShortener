using Microsoft.EntityFrameworkCore;
using Npgsql;
using UrlShortener.Data;
using UrlShortener.DTOs;
using UrlShortener.Models;

namespace UrlShortener.Services;

public sealed class UrlShortenerService : IUrlShortenerService
{
    private const int MaxRetries = 3;

    private readonly AppDbContext _dbContext;
    private readonly ShortCodeGenerator _shortCodeGenerator;

    public UrlShortenerService(AppDbContext dbContext, ShortCodeGenerator shortCodeGenerator)
    {
        _dbContext = dbContext;
        _shortCodeGenerator = shortCodeGenerator;
    }

    public async Task<ShortUrlResponse> CreateShortUrlAsync(
        string originalUrl,
        string baseUrl,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(originalUrl) ||
            !Uri.TryCreate(originalUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException(
                "Invalid URL. Only HTTP and HTTPS URLs are supported.",
                nameof(originalUrl));
        }

        for (var attempt = 0; attempt < MaxRetries; attempt++)
        {
            var entity = new ShortUrl
            {
                ShortCode = _shortCodeGenerator.Generate(),
                OriginalUrl = uri.AbsoluteUri,
                CreatedAt = DateTime.UtcNow
            };

            _dbContext.ShortUrls.Add(entity);

            try
            {
                await _dbContext.SaveChangesAsync(cancellationToken);

                return new ShortUrlResponse(
                    entity.ShortCode,
                    $"{baseUrl.TrimEnd('/')}/{entity.ShortCode}",
                    entity.OriginalUrl,
                    entity.CreatedAt);
            }
            catch (DbUpdateException ex)
                when (ex.InnerException is PostgresException pgEx &&
                      pgEx.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                _dbContext.Entry(entity).State = EntityState.Detached;
            }
        }

        throw new InvalidOperationException(
            "Failed to generate a unique short code after multiple attempts.");
    }

    public async Task<string?> GetOriginalUrlAsync(
        string shortCode,
        CancellationToken cancellationToken = default)
    {
        return await _dbContext.ShortUrls
            .AsNoTracking()
            .Where(u => u.ShortCode == shortCode)
            .Select(u => u.OriginalUrl)
            .FirstOrDefaultAsync(cancellationToken);
    }
}

