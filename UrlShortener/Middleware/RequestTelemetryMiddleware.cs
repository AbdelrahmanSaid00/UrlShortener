using System.Diagnostics;

namespace UrlShortener.Middleware;

public sealed class RequestTelemetryMiddleware
{
    private const string CorrelationIdHeader = "X-Correlation-Id";
    private const int MaxCorrelationIdLength = 64;

    private readonly RequestDelegate _next;
    private readonly ILogger<RequestTelemetryMiddleware> _logger;

    public RequestTelemetryMiddleware(
        RequestDelegate next,
        ILogger<RequestTelemetryMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var correlationId = ResolveCorrelationId(context);

        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;
            headers[CorrelationIdHeader] = correlationId;
            headers["X-Content-Type-Options"] = "nosniff";
            headers["X-Frame-Options"] = "DENY";
            headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
            return Task.CompletedTask;
        });

        var startTimestamp = Stopwatch.GetTimestamp();

        using (_logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = correlationId }))
        {
            try
            {
                await _next(context);
            }
            finally
            {
                var elapsedMs = Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
                var statusCode = context.Response.StatusCode;
                var method = context.Request.Method;
                var path = context.Request.Path;

                if (statusCode >= 500)
                {
                    _logger.LogError(
                        "{Method} {Path} responded {StatusCode} in {ElapsedMs:0.0}ms",
                        method,
                        path,
                        statusCode,
                        elapsedMs);
                }
                else if (statusCode >= 400)
                {
                    _logger.LogWarning(
                        "{Method} {Path} responded {StatusCode} in {ElapsedMs:0.0}ms",
                        method,
                        path,
                        statusCode,
                        elapsedMs);
                }
                else
                {
                    _logger.LogInformation(
                        "{Method} {Path} responded {StatusCode} in {ElapsedMs:0.0}ms",
                        method,
                        path,
                        statusCode,
                        elapsedMs);
                }
            }
        }
    }

    private static string ResolveCorrelationId(HttpContext context)
    {
        if (context.Request.Headers.TryGetValue(CorrelationIdHeader, out var values))
        {
            var candidate = values.FirstOrDefault()?.Trim();
            if (!string.IsNullOrWhiteSpace(candidate) &&
                candidate.Length <= MaxCorrelationIdLength &&
                IsSafeCorrelationId(candidate))
            {
                context.TraceIdentifier = candidate;
                return candidate;
            }
        }

        return context.TraceIdentifier;
    }

    private static bool IsSafeCorrelationId(string value)
    {
        foreach (var ch in value)
        {
            if (!char.IsAsciiLetterOrDigit(ch) && ch is not ('.' or '_' or '-'))
            {
                return false;
            }
        }

        return true;
    }
}

