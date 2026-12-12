using System.Net;
using System.Net.Sockets;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using UrlShortener.Caching;
using UrlShortener.Data;
using UrlShortener.DTOs;
using UrlShortener.Models;
using UrlShortener.Validation;

namespace UrlShortener.Services;

public sealed class UrlShortenerService : IUrlShortenerService
{
    private const int InitialCodeLength = ShortCodeGenerator.CodeLength;
    private const int MaxCodeLength = 12;
    private const int MaxRetriesPerLength = 3;
    private const int DefaultExpirationDays = 30;
    private const int MaxExpirationDays = 365;
    private const int MaxOriginalUrlLength = 2048;

    private readonly AppDbContext _dbContext;
    private readonly ShortCodeGenerator _codeGenerator;
    private readonly IShortUrlCache _cache;
    private readonly ILogger<UrlShortenerService> _logger;

    public UrlShortenerService(
        AppDbContext dbContext,
        ShortCodeGenerator codeGenerator,
        IShortUrlCache cache,
        ILogger<UrlShortenerService> logger)
    {
        _dbContext = dbContext;
        _codeGenerator = codeGenerator;
        _cache = cache;
        _logger = logger;
    }

    public async Task<ShortUrlResponse> CreateShortUrlAsync(
        string originalUrl,
        string baseUrl,
        int? expiresInDays = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(originalUrl))
        {
            throw new ArgumentException(
                "Invalid URL. Only HTTP and HTTPS URLs are supported.",
                nameof(originalUrl));
        }

        if (originalUrl.Length > MaxOriginalUrlLength)
        {
            throw new ArgumentException(
                $"URL exceeds the maximum allowed length of {MaxOriginalUrlLength} characters.",
                nameof(originalUrl));
        }

        if (!Uri.TryCreate(originalUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException(
                "Invalid URL. Only HTTP and HTTPS URLs are supported.",
                nameof(originalUrl));
        }

        if (uri.AbsoluteUri.Length > MaxOriginalUrlLength)
        {
            throw new ArgumentException(
                $"URL exceeds the maximum allowed length of {MaxOriginalUrlLength} characters.",
                nameof(originalUrl));
        }

        ValidateTargetHost(uri, baseUrl);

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

                    await _cache.SetAsync(
                        entity.ShortCode,
                        new CachedShortUrl(
                            Exists: true,
                            ShortUrlId: entity.Id,
                            OriginalUrl: entity.OriginalUrl,
                            ExpiresAt: entity.ExpiresAt),
                        cancellationToken);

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
        if (!ShortCodeValidator.IsValid(shortCode))
        {
            return ShortUrlResolveResult.NotFound;
        }

        var cached = await _cache.GetOrCreateAsync(
            shortCode,
            async ct =>
            {
                var record = await _dbContext.ShortUrls
                    .AsNoTracking()
                    .Where(u => u.ShortCode == shortCode)
                    .Select(u => new { u.Id, u.OriginalUrl, u.ExpiresAt })
                    .FirstOrDefaultAsync(ct);

                if (record is null)
                {
                    return new CachedShortUrl(Exists: false);
                }

                return new CachedShortUrl(
                    Exists: true,
                    ShortUrlId: record.Id,
                    OriginalUrl: record.OriginalUrl,
                    ExpiresAt: record.ExpiresAt);
            },
            cancellationToken);

        if (!cached.Exists)
        {
            return ShortUrlResolveResult.NotFound;
        }

        if (cached.ExpiresAt.HasValue && cached.ExpiresAt.Value <= DateTime.UtcNow)
        {
            return ShortUrlResolveResult.Expired;
        }

        return ShortUrlResolveResult.Found(cached.ShortUrlId, cached.OriginalUrl!);
    }

    private static void ValidateTargetHost(Uri targetUri, string baseUrl)
    {
        if (Uri.TryCreate(baseUrl, UriKind.Absolute, out var baseUri) &&
            targetUri.Host.Equals(baseUri.Host, StringComparison.OrdinalIgnoreCase) &&
            targetUri.Port == baseUri.Port)
        {
            throw new ArgumentException(
                "Shortening URLs pointing to this service is not allowed.",
                "originalUrl");
        }

        var host = targetUri.DnsSafeHost.TrimEnd('.');

        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "Shortening URLs pointing to local or private hosts is not allowed.",
                "originalUrl");
        }

        if (IPAddress.TryParse(host, out var ip) && IsPrivateOrLoopbackIp(ip))
        {
            throw new ArgumentException(
                "Shortening URLs pointing to private or loopback IP addresses is not allowed.",
                "originalUrl");
        }
    }

    private static bool IsPrivateOrLoopbackIp(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        if (IPAddress.IsLoopback(ip))
        {
            return true;
        }

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = ip.GetAddressBytes();
            return bytes[0] == 0 ||                                      // 0.0.0.0/8
                   bytes[0] == 10 ||                                     // 10.0.0.0/8
                   (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) || // 172.16.0.0/12
                   (bytes[0] == 192 && bytes[1] == 168) ||               // 192.168.0.0/16
                   (bytes[0] == 169 && bytes[1] == 254);                 // 169.254.0.0/16
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (IPAddress.IPv6Any.Equals(ip) || ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal)
            {
                return true;
            }

            var bytes = ip.GetAddressBytes();
            return (bytes[0] & 0xFE) == 0xFC;                            // fc00::/7 (ULA)
        }

        return false;
    }
}

