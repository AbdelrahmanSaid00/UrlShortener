using Microsoft.AspNetCore.Mvc;
using UrlShortener.DTOs;
using UrlShortener.Services;

namespace UrlShortener.Controllers;

[ApiController]
public sealed class UrlsController : ControllerBase
{
    private readonly IUrlShortenerService _urlShortenerService;

    public UrlsController(IUrlShortenerService urlShortenerService)
    {
        _urlShortenerService = urlShortenerService;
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

        return result.Status switch
        {
            ShortUrlResolveStatus.Found => Redirect(result.OriginalUrl!),
            ShortUrlResolveStatus.NotFound => NotFound(),
            ShortUrlResolveStatus.Expired => Problem(
                title: "Short URL Expired",
                detail: "This short URL has expired and is no longer available.",
                statusCode: StatusCodes.Status410Gone),
            _ => NotFound()
        };
    }
}

