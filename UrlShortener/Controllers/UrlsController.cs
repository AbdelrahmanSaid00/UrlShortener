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
    public async Task<IActionResult> RedirectToOriginalUrl(
        string shortCode,
        CancellationToken cancellationToken)
    {
        var originalUrl = await _urlShortenerService.GetOriginalUrlAsync(
            shortCode,
            cancellationToken);

        if (originalUrl is null)
        {
            return NotFound();
        }

        return Redirect(originalUrl);
    }
}

