using Microsoft.AspNetCore.Mvc;
using UrlShortener.Analytics;
using UrlShortener.DTOs;
using UrlShortener.Services;

namespace UrlShortener.Controllers;

[ApiController]
public sealed class UrlsController : ControllerBase
{
    private readonly IUrlShortenerService _urlShortenerService;
    private readonly IClickTrackingQueue _clickTrackingQueue;
    private readonly ILogger<UrlsController> _logger;

    public UrlsController(
        IUrlShortenerService urlShortenerService,
        IClickTrackingQueue clickTrackingQueue,
        ILogger<UrlsController> logger)
    {
        _urlShortenerService = urlShortenerService;
        _clickTrackingQueue = clickTrackingQueue;
        _logger = logger;
    }

    [HttpPost("/api/urls")]
    [ProducesResponseType(typeof(ShortUrlResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> CreateShortUrl(
        [FromBody] CreateShortUrlRequest request,
        CancellationToken cancellationToken)
    {
        var baseUrl = $"{Request.Scheme}://{Request.Host}";

        try
        {
            var response = await _urlShortenerService.CreateShortUrlAsync(
                request.OriginalUrl,
                baseUrl,
                request.ExpiresInDays,
                cancellationToken);

            return Created(response.ShortUrl, response);
        }
        catch (ArgumentException ex)
        {
            return Problem(
                title: "Invalid Request",
                detail: ex.Message,
                statusCode: StatusCodes.Status400BadRequest);
        }
    }

    [HttpGet("/{shortCode}")]
    [ProducesResponseType(StatusCodes.Status302Found)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status410Gone)]
    public async Task<IActionResult> RedirectToOriginalUrl(
        string shortCode,
        CancellationToken cancellationToken)
    {
        var result = await _urlShortenerService.ResolveShortUrlAsync(
            shortCode,
            cancellationToken);

        if (result.Status == ShortUrlResolveStatus.Found)
        {
            var clickMessage = new ClickEventMessage(
                ShortUrlId: result.ShortUrlId!.Value,
                ClickedAt: DateTime.UtcNow,
                IpAddress: HttpContext.Connection.RemoteIpAddress?.ToString(),
                UserAgent: Request.Headers.UserAgent.ToString(),
                Referer: Request.Headers.Referer.ToString());

            var enqueued = _clickTrackingQueue.TryEnqueue(clickMessage);
            if (!enqueued)
            {
                _logger.LogWarning(
                    "Click tracking queue is full; dropped click event for ShortUrlId {ShortUrlId}.",
                    result.ShortUrlId.Value);
            }

            return Redirect(result.OriginalUrl!);
        }

        return result.Status switch
        {
            ShortUrlResolveStatus.NotFound => NotFound(),
            ShortUrlResolveStatus.Expired => Problem(
                title: "Short URL Expired",
                detail: "This short URL has expired and is no longer available.",
                statusCode: StatusCodes.Status410Gone),
            _ => NotFound()
        };
    }
}

