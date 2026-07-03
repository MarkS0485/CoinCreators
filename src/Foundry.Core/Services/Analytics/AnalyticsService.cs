using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Foundry.Core.Data;
using Foundry.Core.Models.Analytics;

namespace Foundry.Core.Services.Analytics;

/// <summary>
/// Default implementation. Singleton  -  channels stay open for the lifetime of
/// the app and the <see cref="AnalyticsWriter"/> hosted service drains them.
/// All recording calls are O(1)  -  they just write to an in-memory channel.
/// </summary>
public sealed class AnalyticsService : IAnalyticsService
{
    public const string SessionCookieName = "foundry_an_sid";
    public const string VisitorCookieName = "foundry_an_vid";
    public const string HttpItemKey       = "AnalyticsSession";
    private static readonly TimeSpan SessionMaxAge = TimeSpan.FromHours(12);
    private static readonly TimeSpan SessionIdle   = TimeSpan.FromMinutes(60);
    private static readonly TimeSpan VisitorMaxAge = TimeSpan.FromDays(365);
    private static readonly TimeSpan BackfillCutoff = TimeSpan.FromDays(90);

    private readonly IServiceScopeFactory _scopes;
    private readonly IGeoLookup _geo;
    private readonly ILogger<AnalyticsService> _log;

    // Bounded so a write storm cannot run the process out of memory.
    private const int ChannelCapacity = 10_000;

    public Channel<AnalyticsRequest>     Requests     { get; } = MakeChannel<AnalyticsRequest>();
    public Channel<AnalyticsPageView>    PageViews    { get; } = MakeChannel<AnalyticsPageView>();
    public Channel<AnalyticsEvent>       Events       { get; } = MakeChannel<AnalyticsEvent>();
    public Channel<AnalyticsPerformance> Performances { get; } = MakeChannel<AnalyticsPerformance>();
    public Channel<AnalyticsError>       Errors       { get; } = MakeChannel<AnalyticsError>();
    public Channel<AnalyticsLogin>       Logins       { get; } = MakeChannel<AnalyticsLogin>();

    // Touched session ids since last flush. Drained on a timer.
    public ConcurrentDictionary<Guid, DateTime> Touches { get; } = new();

    // Pending "promote anon session to user" instructions.
    public ConcurrentDictionary<Guid, (string UserId, string UserName)> UserPromotions { get; } = new();

    // API-key callers can't carry cookies, so we key their analytics sessions
    // by the ApiKeyId claim instead. One rolling session per key, recreated
    // when it goes stale (same idle / max-age windows as cookie sessions).
    // The map only holds the live session id  -  the actual row lives in DB.
    private readonly ConcurrentDictionary<Guid, Guid> _apiKeySessions = new();

    private static Channel<T> MakeChannel<T>() =>
        Channel.CreateBounded<T>(new BoundedChannelOptions(ChannelCapacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest, // never block request thread
            SingleReader = true,
            SingleWriter = false,
        });

    public AnalyticsService(IServiceScopeFactory scopes, IGeoLookup geo, ILogger<AnalyticsService> log)
    {
        _scopes = scopes;
        _geo    = geo;
        _log    = log;
    }

    public async Task<AnalyticsSession> EnsureSessionAsync(HttpContext ctx, CancellationToken ct = default)
    {
        if (ctx.Items.TryGetValue(HttpItemKey, out var cached) && cached is AnalyticsSession cs)
            return cs;

        var now = DateTime.UtcNow;
        AnalyticsSession? session;

        // API-key callers (the reseller API, future scripts) never carry cookies.
        // Key their sessions by the ApiKeyId claim so each key gets one rolling
        // session that aggregates its request stream  -  exactly the way a browser
        // cookie does for users on the frontend.
        if (TryGetApiKeyId(ctx, out var apiKeyId))
        {
            session = await EnsureApiKeySessionAsync(ctx, apiKeyId, now, ct);
            ctx.Items[HttpItemKey]   = session;
            Touches[session.SessionId] = now;
            return session;
        }

        // Long-lived per-browser visitor id (separate from sid). Survives session
        // expiry, so a returning anon visitor's sessions can be linked together
        // and backfilled with a UserId once they sign in.
        var vid = ReadOrIssueVisitorCookie(ctx);
        session = null;

        // Existing cookie?
        if (ctx.Request.Cookies.TryGetValue(SessionCookieName, out var raw) &&
            Guid.TryParse(raw, out var sid))
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            session = await db.AnalyticsSessions.FirstOrDefaultAsync(s => s.SessionId == sid, ct);

            // Expire if too old or idled.
            if (session is not null &&
                (now - session.StartedUtc > SessionMaxAge || now - session.LastSeenUtc > SessionIdle))
            {
                session.EndedUtc   = session.LastSeenUtc;
                session.DurationMs = (long)(session.LastSeenUtc - session.StartedUtc).TotalMilliseconds;
                await db.SaveChangesAsync(ct);
                session = null;
            }
        }

        if (session is null)
        {
            var parsed = UserAgentParser.Parse(ctx.Request.Headers.UserAgent);
            var ip     = ctx.Connection.RemoteIpAddress;

            session = new AnalyticsSession
            {
                SessionId      = Guid.NewGuid(),
                VisitorId      = vid,
                StartedUtc     = now,
                LastSeenUtc    = now,
                IpAddress      = ip?.ToString(),
                UserAgent      = TrimNullable(ctx.Request.Headers.UserAgent.ToString(), 512),
                BrowserName    = parsed.Browser,
                BrowserVersion = parsed.BrowserVersion,
                OsName         = parsed.Os,
                OsVersion      = parsed.OsVersion,
                DeviceType     = parsed.Device,
                IsBot          = parsed.IsBot,
                Language       = TrimNullable(ctx.Request.Headers.AcceptLanguage.ToString(), 32),
                Referrer       = TrimNullable(ctx.Request.Headers.Referer.ToString(), 2048),
                LandingPath    = TrimNullable(ctx.Request.Path.Value, 2048),
                Country        = await _geo.LookupCountryAsync(ip, ct),
            };

            if (ctx.User.Identity?.IsAuthenticated == true)
            {
                session.IsAuthenticated = true;
                session.UserName        = ctx.User.Identity.Name;
                session.UserId          = ctx.User.Claims.FirstOrDefault(c => c.Type == System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            }

            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.AnalyticsSessions.Add(session);
            await db.SaveChangesAsync(ct);

            ctx.Response.Cookies.Append(SessionCookieName, session.SessionId.ToString(),
                new CookieOptions
                {
                    HttpOnly = true,
                    IsEssential = true,
                    SameSite = SameSiteMode.Lax,
                    Secure = ctx.Request.IsHttps,
                    Expires = DateTimeOffset.UtcNow.AddHours(12),
                });
        }
        else if (ctx.User.Identity?.IsAuthenticated == true && string.IsNullOrEmpty(session.UserId))
        {
            // Anon session became authenticated mid-flight  -  promote now.
            var userId = ctx.User.Claims.FirstOrDefault(c => c.Type == System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            if (!string.IsNullOrEmpty(userId))
                UserPromotions[session.SessionId] = (userId, ctx.User.Identity.Name ?? "");
        }

        ctx.Items[HttpItemKey] = session;
        Touches[session.SessionId] = now;
        return session;
    }

    private static bool TryGetApiKeyId(HttpContext ctx, out Guid apiKeyId)
    {
        apiKeyId = Guid.Empty;
        var claim = ctx.User.Claims.FirstOrDefault(c => c.Type == "ApiKeyId")?.Value;
        return !string.IsNullOrEmpty(claim) && Guid.TryParse(claim, out apiKeyId);
    }

    /// <summary>
    /// Returns the live <see cref="AnalyticsSession"/> for an API-key caller,
    /// creating one (and closing any stale predecessor) when needed. Mirrors
    /// the cookie path but keyed off the ApiKeyId claim instead of a cookie.
    /// No cookies are written  -  the API client can't read them.
    /// </summary>
    private async Task<AnalyticsSession> EnsureApiKeySessionAsync(
        HttpContext ctx, Guid apiKeyId, DateTime now, CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        AnalyticsSession? session = null;

        if (_apiKeySessions.TryGetValue(apiKeyId, out var sid))
        {
            session = await db.AnalyticsSessions.FirstOrDefaultAsync(s => s.SessionId == sid, ct);
            if (session is not null &&
                (now - session.StartedUtc  > SessionMaxAge ||
                 now - session.LastSeenUtc > SessionIdle))
            {
                session.EndedUtc   = session.LastSeenUtc;
                session.DurationMs = (long)(session.LastSeenUtc - session.StartedUtc).TotalMilliseconds;
                await db.SaveChangesAsync(ct);
                _apiKeySessions.TryRemove(apiKeyId, out _);
                session = null;
            }
        }

        if (session is null)
        {
            var parsed = UserAgentParser.Parse(ctx.Request.Headers.UserAgent);
            var ip     = ctx.Connection.RemoteIpAddress;
            var uid    = ctx.User.Claims.FirstOrDefault(c => c.Type == System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;

            session = new AnalyticsSession
            {
                SessionId       = Guid.NewGuid(),
                StartedUtc      = now,
                LastSeenUtc     = now,
                IpAddress       = ip?.ToString(),
                UserAgent       = TrimNullable(ctx.Request.Headers.UserAgent.ToString(), 512),
                BrowserName     = parsed.Browser,
                BrowserVersion  = parsed.BrowserVersion,
                OsName          = parsed.Os,
                OsVersion       = parsed.OsVersion,
                // Discriminator the admin dashboard can filter on, distinct from
                // browser device types ("mobile" / "tablet" / "desktop" / "bot").
                DeviceType      = "api-key",
                IsBot           = false,
                IsAuthenticated = true,
                UserId          = uid,
                UserName        = ctx.User.Identity?.Name,
                Language        = TrimNullable(ctx.Request.Headers.AcceptLanguage.ToString(), 32),
                LandingPath     = TrimNullable(ctx.Request.Path.Value, 2048),
                Country         = await _geo.LookupCountryAsync(ip, ct),
            };

            db.AnalyticsSessions.Add(session);
            await db.SaveChangesAsync(ct);
            _apiKeySessions[apiKeyId] = session.SessionId;
        }

        return session;
    }

    /// <summary>
    /// Read the long-lived visitor cookie or issue a fresh one. Always returns a
    /// usable Guid. Cookie is HttpOnly and IsEssential  -  sent before any consent
    /// banner, like the existing session cookie.
    /// </summary>
    private static Guid ReadOrIssueVisitorCookie(HttpContext ctx)
    {
        if (ctx.Request.Cookies.TryGetValue(VisitorCookieName, out var raw) &&
            Guid.TryParse(raw, out var existing))
        {
            return existing;
        }

        var vid = Guid.NewGuid();
        ctx.Response.Cookies.Append(VisitorCookieName, vid.ToString(),
            new CookieOptions
            {
                HttpOnly    = true,
                IsEssential = true,
                SameSite    = SameSiteMode.Lax,
                Secure      = ctx.Request.IsHttps,
                Expires     = DateTimeOffset.UtcNow.Add(VisitorMaxAge),
            });
        return vid;
    }

    /// <summary>
    /// Replace the visitor cookie with a fresh GUID. Called from the sign-in
    /// path when a different user signs in on a browser that previously belonged
    /// to someone else, to keep visitor lineages from mixing.
    /// </summary>
    public Guid RotateVisitorCookie(HttpContext ctx)
    {
        var vid = Guid.NewGuid();
        ctx.Response.Cookies.Append(VisitorCookieName, vid.ToString(),
            new CookieOptions
            {
                HttpOnly    = true,
                IsEssential = true,
                SameSite    = SameSiteMode.Lax,
                Secure      = ctx.Request.IsHttps,
                Expires     = DateTimeOffset.UtcNow.Add(VisitorMaxAge),
            });
        return vid;
    }

    public void TouchSession(Guid sessionId, DateTime utcNow) => Touches[sessionId] = utcNow;

    public void MarkSessionUser(Guid sessionId, string userId, string userName) =>
        UserPromotions[sessionId] = (userId, userName);

    public async Task<int> BackfillVisitorAsync(Guid visitorId, string userId, string userName, CancellationToken ct = default)
    {
        var cutoff = DateTime.UtcNow - BackfillCutoff;
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.AnalyticsSessions
            .Where(s => s.VisitorId == visitorId
                     && s.UserId == null
                     && s.StartedUtc >= cutoff)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.UserId, userId)
                .SetProperty(x => x.UserName, userName)
                .SetProperty(x => x.IsAuthenticated, true), ct);
    }

    public async Task<string?> GetLastUserIdForVisitorAsync(Guid visitorId, CancellationToken ct = default)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.AnalyticsSessions
            .Where(s => s.VisitorId == visitorId && s.UserId != null)
            .OrderByDescending(s => s.StartedUtc)
            .Select(s => s.UserId)
            .FirstOrDefaultAsync(ct);
    }

    public void EnqueueRequest    (AnalyticsRequest req)      => Try(Requests.Writer, req);
    public void EnqueuePageView   (AnalyticsPageView pv)      => Try(PageViews.Writer, pv);
    public void EnqueueEvent      (AnalyticsEvent ev)         => Try(Events.Writer, ev);
    public void EnqueuePerformance(AnalyticsPerformance perf) => Try(Performances.Writer, perf);
    public void EnqueueError      (AnalyticsError err)        => Try(Errors.Writer, err);
    public void EnqueueLogin      (AnalyticsLogin login)      => Try(Logins.Writer, login);

    private void Try<T>(ChannelWriter<T> w, T item)
    {
        if (!w.TryWrite(item))
            _log.LogWarning("Analytics channel for {Type} is full  -  dropping record.", typeof(T).Name);
    }

    private static string? TrimNullable(string? s, int max) =>
        string.IsNullOrEmpty(s) ? null : (s.Length > max ? s[..max] : s);
}
