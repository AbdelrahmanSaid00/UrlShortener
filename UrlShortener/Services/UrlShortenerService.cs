using Microsoft.EntityFrameworkCore;
using Npgsql;
using UrlShortener.Data;
using UrlShortener.DTOs;
using UrlShortener.Models;

namespace UrlShortener.Services;

public sealed class UrlShortenerService : IUrlShortenerService
{
    private const int InitialCodeLength = ShortCodeGenerator.CodeLength;
    private const int MaxCodeLength = 12;
    private const int MaxRetriesPerLength = 3;
    private const int DefaultExpirationDays = 30;
    private const int MaxExpirationDays = 365;

    private readonly AppDbContext _dbContext;
    private readonly ShortCodeGenerator _codeGenerator;
    private readonly ILogger<UrlShortenerService> _logger;

    public UrlShortenerService(
        AppDbContext dbContext,
        ShortCodeGenerator codeGenerator,
        ILogger<UrlShortenerService> logger)
    {
        _dbContext = dbContext;
        _codeGenerator = codeGenerator;
        _logger = logger;
    }

    public async Task<ShortUrlResponse> CreateShortUrlAsync(
        string originalUrl,
        string baseUrl,
        int? expiresInDays = null,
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

        var effectiveExpirationDays = expiresInDays ?? DefaultExpirationDays;
        if (effectiveExpirationDays < 1 || effectiveExpirationDays > MaxExpirationDays)
        {
            throw new ArgumentException(
                $"Expiration must be between 1 and {MaxExpirationDays} days.",
                nameof(expiresInDays));
        }

        for (int length = InitialCodeLength; length <= MaxCodeLength; length++)
        {
            for (int attempt = 1; attempt <= MaxRetriesPerLength; attempt++)
            {
                var now = DateTime.UtcNow;
                var entity = new ShortUrl
                {
                    ShortCode = _codeGenerator.Generate(length),
                    OriginalUrl = uri.AbsoluteUri,
                    CreatedAt = now,
                    ExpiresAt = now.AddDays(effectiveExpirationDays)
                };

                _dbContext.ShortUrls.Add(entity);

                try
                {
                    await _dbContext.SaveChangesAsync(cancellationToken);

                    return new ShortUrlResponse(
                        entity.ShortCode,
                        $"{baseUrl.TrimEnd('/')}/{entity.ShortCode}",
                        entity.OriginalUrl,
                        entity.CreatedAt,
                        entity.ExpiresAt);
                }
                catch (DbUpdateException ex)
                    when (ex.InnerException is PostgresException pgEx &&
                          pgEx.SqlState == PostgresErrorCodes.UniqueViolation)
                {
                    _dbContext.Entry(entity).State = EntityState.Detached;
                }
            }

            if (length < MaxCodeLength)
            {
                _logger.LogWarning(
                    "Exhausted {MaxRetries} attempts for short code length {CurrentLength} due to unique constraint collisions. Escalating to length {NextLength}.",
                    MaxRetriesPerLength,
                    length,
                    length + 1);
            }
        }

        throw new InvalidOperationException(
            $"Failed to generate a unique short code after escalating from length {InitialCodeLength} to {MaxCodeLength}.");
    }

    public async Task<ShortUrlResolveResult> ResolveShortUrlAsync(
        string shortCode,
        CancellationToken cancellationToken = default)
    {
        var record = await _dbContext.ShortUrls
            .AsNoTracking()
            .Where(u => u.ShortCode == shortCode)
            .Select(u => new { u.OriginalUrl, u.ExpiresAt })
            .FirstOrDefaultAsync(cancellationToken);

        if (record is null)
        {
            return ShortUrlResolveResult.NotFound;
        }

        if (record.ExpiresAt.HasValue && record.ExpiresAt.Value <= DateTime.UtcNow)
        {
            return ShortUrlResolveResult.Expired;
        }

        return ShortUrlResolveResult.Found(record.OriginalUrl);
    }
}

