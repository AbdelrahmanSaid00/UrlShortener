namespace UrlShortener.DTOs;

public sealed record CreateShortUrlRequest(string OriginalUrl, int? ExpiresInDays = null);

