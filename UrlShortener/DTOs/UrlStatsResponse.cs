namespace UrlShortener.DTOs;

public sealed record StatCountItem(string Name, long Count);

public sealed record DailyClickItem(DateOnly Date, long Count);

public sealed record UrlStatsResponse(
    string ShortCode,
    string OriginalUrl,
    DateTime CreatedAt,
    DateTime? ExpiresAt,
    bool IsExpired,
    long TotalClicks,
    long UniqueVisitors,
    long ClicksLast24Hours,
    long ClicksLast7Days,
    IReadOnlyList<StatCountItem> TopDevices,
    IReadOnlyList<StatCountItem> TopBrowsers,
    IReadOnlyList<StatCountItem> TopReferers,
    IReadOnlyList<DailyClickItem> DailyClicks);

