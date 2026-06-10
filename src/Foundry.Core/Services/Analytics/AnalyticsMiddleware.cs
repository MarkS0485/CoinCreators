using System.Diagnostics;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Foundry.Core.Models.Analytics;

namespace Foundry.Core.Services.Analytics;

/// <summary>
/// Sits high in the pipeline. For each request it (a) attaches an analytics
/// session, (b) measures timing and byte counts, (c) captures any unhandled
/// exception that bubbles up and (d) enqueues an <see cref="AnalyticsRequest"/>.
/// </summary>
public sealed class AnalyticsMiddleware
{
    private readonly RequestDelegate _next;
    private readonly IAnalyticsService _svc;
    private readonly ILogger<AnalyticsMiddleware> _log;

    /// <summary>
    /// Paths we deliberately do NOT record. Avoids the recursive-storm where
    /// the client beacon endpoint logs itself, skips static asset noise, the
    /// Forge agent WebSocket channel, and the health probe.
    /// </summary>
    private static readonly string[] SkipPrefixes =
    {
        "/api/analytics",
        "/forge/agent",
        "/health",
        "/_framework/",
        "/_vs/",
        "/css/",
        "/js/",
        "/lib/",
        "/vendor/",
        "/assets/",
        "/images/",
        "/img/",
        "/fonts/",
        "/favicon",
    };

    private static readonly string[] SkipExtensions =
    {
        ".css", ".js", ".map", ".png", ".jpg", ".jpeg", ".gif", ".webp",
        ".svg", ".ico", ".woff", ".woff2", ".ttf", ".otf",
    };

    public AnalyticsMiddleware(RequestDelegate next, IAnalyticsService svc, ILogger<AnalyticsMiddleware> log)
    {
        _next = next;
        _svc  = svc;
        _log  = log;
    }

    public async Task Invoke(HttpContext ctx)
    {
        var path = ctx.Request.Path.Value ?? "/";

        if (ShouldSkip(path))
        {
            await _next(ctx);
            return;
        }

        AnalyticsSession? session;
        try
        {
            session = await _svc.EnsureSessionAsync(ctx);
        }
        catch (Exception ex)
        {
            // Never let analytics break the request.
            _log.LogError(ex, "Analytics EnsureSession failed.");
            await _next(ctx);
            return;
        }

        var sw = Stopwatch.StartNew();
        var startedUtc = DateTime.UtcNow;
        Exception? captured = null;
        long bytesReceived = ctx.Request.ContentLength ?? 0;

        try
        {
            await _next(ctx);
        }
        catch (Exception ex)
        {
            captured = ex;
            throw;
        }
        finally
        {
            sw.Stop();

            try
            {
                var req = new AnalyticsRequest
                {
                    SessionId   = session.SessionId,
                    StartedUtc  = startedUtc,
                    DurationMs  = sw.ElapsedMilliseconds,
                    Method      = ctx.Request.Method,
                    Path        = Trim(path, 2048) ?? "/",
                    QueryString = ctx.Request.QueryString.HasValue ? Trim(ctx.Request.QueryString.Value, 2048) : null,
                    StatusCode  = ctx.Response.StatusCode,
                    BytesReceived = bytesReceived,
                    BytesSent     = ctx.Response.ContentLength ?? 0,
                    IpAddress   = ctx.Connection.RemoteIpAddress?.ToString(),
                    UserAgent   = Trim(ctx.Request.Headers.UserAgent.ToString(), 512),
                    UserId      = ctx.User.Identity?.IsAuthenticated == true
                                  ? ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)
                                  : null,
                    Referrer    = Trim(ctx.Request.Headers.Referer.ToString(), 2048),
                    ContentType = Trim(ctx.Response.ContentType, 128),
                    TraceId     = Activity.Current?.Id ?? ctx.TraceIdentifier,
                };

                if (ctx.GetRouteData() is { } rd && rd.Values.Count > 0)
                {
                    req.Area       = Trim(rd.Values["area"]?.ToString(), 128);
                    req.Controller = Trim(rd.Values["controller"]?.ToString(), 128);
                    req.Action     = Trim(rd.Values["action"]?.ToString(), 128);
                }

                if (captured is not null)
                {
                    req.ExceptionType    = Trim(captured.GetType().FullName, 256);
                    req.ExceptionMessage = Trim(captured.Message, 2048);
                    req.ExceptionStack   = captured.ToString();
                }

                _svc.EnqueueRequest(req);
                _svc.TouchSession(session.SessionId, DateTime.UtcNow);

                // If we just transitioned from anonymous to signed-in, capture that.
                if (ctx.User.Identity?.IsAuthenticated == true && string.IsNullOrEmpty(session.UserId))
                {
                    var uid = ctx.User.FindFirstValue(ClaimTypes.NameIdentifier);
                    if (!string.IsNullOrEmpty(uid))
                        _svc.MarkSessionUser(session.SessionId, uid, ctx.User.Identity.Name ?? "");
                }
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Failed to enqueue analytics request row.");
            }
        }
    }

    private static bool ShouldSkip(string path)
    {
        var p = path.ToLowerInvariant();
        foreach (var pre in SkipPrefixes)
            if (p.StartsWith(pre, StringComparison.Ordinal)) return true;
        foreach (var ext in SkipExtensions)
            if (p.EndsWith(ext, StringComparison.Ordinal)) return true;
        return false;
    }

    private static string? Trim(string? s, int max) =>
        string.IsNullOrEmpty(s) ? null : (s.Length > max ? s[..max] : s);
}

public static class AnalyticsMiddlewareExtensions
{
    public static IApplicationBuilder UseAnalytics(this IApplicationBuilder app) =>
        app.UseMiddleware<AnalyticsMiddleware>();
}
