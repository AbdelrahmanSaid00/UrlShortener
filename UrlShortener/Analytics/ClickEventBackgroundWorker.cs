using Microsoft.EntityFrameworkCore;
using Npgsql;
using UrlShortener.Data;
using UrlShortener.Models;

namespace UrlShortener.Analytics;

public sealed class ClickEventBackgroundWorker : BackgroundService
{
    private const int BatchSize = 50;
    private const int MaxFlushAttempts = 3;
    private static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan InitialRetryDelay = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan ShutdownFlushTimeout = TimeSpan.FromSeconds(5);

    private const int IpAddressMaxLength = 45;
    private const int DeviceTypeMaxLength = 50;
    private const int BrowserMaxLength = 100;
    private const int RefererMaxLength = 2048;

    private readonly IClickTrackingQueue _queue;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ClickEventBackgroundWorker> _logger;

    public ClickEventBackgroundWorker(
        IClickTrackingQueue queue,
        IServiceScopeFactory scopeFactory,
        ILogger<ClickEventBackgroundWorker> logger)
    {
        _queue = queue;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var batch = new List<ClickEventMessage>(BatchSize);

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                if (!await _queue.Reader.WaitToReadAsync(stoppingToken))
                {
                    break;
                }

                while (batch.Count < BatchSize && _queue.Reader.TryRead(out var msg))
                {
                    batch.Add(msg);
                }

                if (batch.Count > 0 && batch.Count < BatchSize)
                {
                    using var flushCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    flushCts.CancelAfter(FlushInterval);

                    try
                    {
                        while (batch.Count < BatchSize &&
                               await _queue.Reader.WaitToReadAsync(flushCts.Token))
                        {
                            while (batch.Count < BatchSize && _queue.Reader.TryRead(out var msg))
                            {
                                batch.Add(msg);
                            }
                        }
                    }
                    catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
                    {
                        // Flush interval elapsed; proceed to flush the collected batch.
                    }
                }

                if (batch.Count > 0)
                {
                    await FlushBatchAsync(batch, stoppingToken);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Graceful shutdown requested; remaining items will be flushed below.
        }

        using var shutdownCts = new CancellationTokenSource(ShutdownFlushTimeout);

        try
        {
            if (batch.Count >= BatchSize)
            {
                await FlushBatchAsync(batch, shutdownCts.Token);
            }

            while (_queue.Reader.TryRead(out var remaining))
            {
                batch.Add(remaining);
                if (batch.Count >= BatchSize)
                {
                    await FlushBatchAsync(batch, shutdownCts.Token);
                }
            }

            if (batch.Count > 0)
            {
                await FlushBatchAsync(batch, shutdownCts.Token);
            }
        }
        catch (OperationCanceledException)
        {
            var remainingCount = batch.Count + (_queue.Reader.CanCount ? _queue.Reader.Count : 0);
            _logger.LogWarning(
                "Graceful shutdown flush timed out after {TimeoutSeconds}s with {RemainingCount} un-flushed click event(s).",
                ShutdownFlushTimeout.TotalSeconds,
                remainingCount);
        }
    }

    private async Task FlushBatchAsync(List<ClickEventMessage> batch, CancellationToken ct)
    {
        for (var attempt = 1; attempt <= MaxFlushAttempts; attempt++)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();

                var entities = batch.Select(MapToEntity).ToList();
                dbContext.ClickEvents.AddRange(entities);
                await dbContext.SaveChangesAsync(ct);

                _logger.LogInformation("Flushed {Count} click events to the database.", entities.Count);
                batch.Clear();
                return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                if (ex is DbUpdateException { InnerException: PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation } } &&
                    batch.Count > 1)
                {
                    await RecoverFromForeignKeyViolationAsync(batch, ct);
                    return;
                }

                if (IsNonRetryableException(ex) || attempt == MaxFlushAttempts)
                {
                    _logger.LogError(
                        ex,
                        "Dropping batch of {Count} click events after {Attempt} attempt(s).",
                        batch.Count,
                        attempt);
                    batch.Clear();
                    return;
                }

                var delay = TimeSpan.FromMilliseconds(
                    InitialRetryDelay.TotalMilliseconds * Math.Pow(2, attempt - 1));

                _logger.LogWarning(
                    ex,
                    "Failed to flush {Count} click events (attempt {Attempt}/{MaxAttempts}). Retrying in {DelayMs}ms.",
                    batch.Count,
                    attempt,
                    MaxFlushAttempts,
                    delay.TotalMilliseconds);

                await Task.Delay(delay, ct);
            }
        }
    }

    private async Task RecoverFromForeignKeyViolationAsync(
        List<ClickEventMessage> batch,
        CancellationToken ct)
    {
        try
        {
            using var recoveryScope = _scopeFactory.CreateScope();
            var recoveryDbContext = recoveryScope.ServiceProvider.GetRequiredService<AppDbContext>();

            var distinctShortUrlIds = batch
                .Select(m => m.ShortUrlId)
                .Distinct()
                .ToList();

            var existingShortUrlIds = await recoveryDbContext.ShortUrls
                .AsNoTracking()
                .Where(u => distinctShortUrlIds.Contains(u.Id))
                .Select(u => u.Id)
                .ToHashSetAsync(ct);

            var validMessages = batch
                .Where(m => existingShortUrlIds.Contains(m.ShortUrlId))
                .ToList();

            var droppedCount = batch.Count - validMessages.Count;

            _logger.LogWarning(
                "Foreign key violation (23503) detected in batch of {TotalCount} click events. Dropped {DroppedCount} orphaned event(s); {ValidCount} valid event(s) remain.",
                batch.Count,
                droppedCount,
                validMessages.Count);

            if (validMessages.Count > 0)
            {
                var validEntities = validMessages.Select(MapToEntity).ToList();
                recoveryDbContext.ClickEvents.AddRange(validEntities);
                await recoveryDbContext.SaveChangesAsync(ct);

                _logger.LogInformation(
                    "Recovered and flushed {Count} valid click events to the database.",
                    validEntities.Count);
            }
        }
        catch (Exception recoveryEx)
        {
            _logger.LogError(
                recoveryEx,
                "Failed to recover valid click events from batch of {Count} after foreign key violation (23503). Dropping batch.",
                batch.Count);
        }
        finally
        {
            batch.Clear();
        }
    }

    private static bool IsNonRetryableException(Exception ex)
    {
        return ex is DbUpdateException { InnerException: PostgresException pgEx } &&
               pgEx.SqlState is not null &&
               (pgEx.SqlState.StartsWith("22", StringComparison.Ordinal) ||
                pgEx.SqlState.StartsWith("23", StringComparison.Ordinal));
    }

    private static ClickEvent MapToEntity(ClickEventMessage message)
    {
        var ipAddress = string.IsNullOrWhiteSpace(message.IpAddress)
            ? "Unknown"
            : Truncate(message.IpAddress.Trim(), IpAddressMaxLength);

        var deviceType = Truncate(ParseDeviceType(message.UserAgent), DeviceTypeMaxLength);
        var browser = Truncate(ParseBrowser(message.UserAgent), BrowserMaxLength);
        var referer = string.IsNullOrWhiteSpace(message.Referer)
            ? null
            : Truncate(message.Referer.Trim(), RefererMaxLength);

        return new ClickEvent
        {
            ShortUrlId = message.ShortUrlId,
            ClickedAt = EnsureUtc(message.ClickedAt),
            IpAddress = ipAddress,
            DeviceType = deviceType,
            Browser = browser,
            Referer = referer
        };
    }

    private static DateTime EnsureUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
    };

    private static string ParseDeviceType(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent))
        {
            return "Unknown";
        }

        if (userAgent.Contains("bot", StringComparison.OrdinalIgnoreCase) ||
            userAgent.Contains("crawler", StringComparison.OrdinalIgnoreCase) ||
            userAgent.Contains("spider", StringComparison.OrdinalIgnoreCase) ||
            userAgent.Contains("curl", StringComparison.OrdinalIgnoreCase) ||
            userAgent.Contains("wget", StringComparison.OrdinalIgnoreCase) ||
            userAgent.Contains("postman", StringComparison.OrdinalIgnoreCase) ||
            userAgent.Contains("httpclient", StringComparison.OrdinalIgnoreCase))
        {
            return "Bot";
        }

        if (userAgent.Contains("ipad", StringComparison.OrdinalIgnoreCase) ||
            userAgent.Contains("tablet", StringComparison.OrdinalIgnoreCase) ||
            (userAgent.Contains("android", StringComparison.OrdinalIgnoreCase) &&
             !userAgent.Contains("mobile", StringComparison.OrdinalIgnoreCase)))
        {
            return "Tablet";
        }

        if (userAgent.Contains("mobi", StringComparison.OrdinalIgnoreCase) ||
            userAgent.Contains("iphone", StringComparison.OrdinalIgnoreCase) ||
            userAgent.Contains("ipod", StringComparison.OrdinalIgnoreCase) ||
            userAgent.Contains("android", StringComparison.OrdinalIgnoreCase) ||
            userAgent.Contains("windows phone", StringComparison.OrdinalIgnoreCase))
        {
            return "Mobile";
        }

        return "Desktop";
    }

    private static string ParseBrowser(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent))
        {
            return "Unknown";
        }

        if (userAgent.Contains("Edg/", StringComparison.OrdinalIgnoreCase) ||
            userAgent.Contains("Edge/", StringComparison.OrdinalIgnoreCase))
        {
            return "Edge";
        }

        if (userAgent.Contains("OPR/", StringComparison.OrdinalIgnoreCase) ||
            userAgent.Contains("Opera", StringComparison.OrdinalIgnoreCase))
        {
            return "Opera";
        }

        if (userAgent.Contains("Firefox/", StringComparison.OrdinalIgnoreCase))
        {
            return "Firefox";
        }

        if (userAgent.Contains("Chrome/", StringComparison.OrdinalIgnoreCase) ||
            userAgent.Contains("CriOS/", StringComparison.OrdinalIgnoreCase))
        {
            return "Chrome";
        }

        if (userAgent.Contains("Safari/", StringComparison.OrdinalIgnoreCase))
        {
            return "Safari";
        }

        if (userAgent.Contains("curl/", StringComparison.OrdinalIgnoreCase))
        {
            return "curl";
        }

        if (userAgent.Contains("PostmanRuntime", StringComparison.OrdinalIgnoreCase))
        {
            return "Postman";
        }

        return "Other";
    }

    private static string Truncate(string value, int maxLength)
    {
        return value.Length <= maxLength ? value : value[..maxLength];
    }
}

