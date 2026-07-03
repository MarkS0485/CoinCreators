using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Foundry.Core.Models.Analytics;
using Foundry.Core.Services.Analytics;

namespace Foundry.Core.Controllers.Api;

/// <summary>
/// Receives the beacon payload from <c>analytics.js</c> running in every
/// visitor's browser. Anonymous on purpose  -  every browser session can write,
/// but each row is bound to the cookie-tracked analytics session id so we
/// always know which session it came from.
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("api/analytics")]
public class AnalyticsBeaconController : ControllerBase
{
    private readonly IAnalyticsService _an;
    private readonly IMemoryCache _cache;
    private readonly ILogger<AnalyticsBeaconController> _log;

    // Lightweight per-IP guard so the anonymous beacon can't become a log-flood
    // vector. A fixed window of N ingest POSTs per IP per minute; over the cap we
    // 429 (the JS just drops the batch). This is intentionally generous  -  a busy
    // tab flushes at most every 5s plus unload beacons.
    private const int MaxIngestsPerWindow = 120;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    public AnalyticsBeaconController(IAnalyticsService an, IMemoryCache cache, ILogger<AnalyticsBeaconController> log)
    {
        _an    = an;
        _cache = cache;
        _log   = log;
    }

    public class IngestPayload
    {
        public string? PageId { get; set; }
        public string? Url    { get; set; }
        public string? Ref    { get; set; }
        public string? Title  { get; set; }
        public List<JsonElement>? Events { get; set; }
    }

    [HttpPost("ingest")]
    [IgnoreAntiforgeryToken]
    public async Task<IActionResult> Ingest([FromBody] IngestPayload payload)
    {
        if (!AllowRequest())
            return StatusCode(StatusCodes.Status429TooManyRequests);

        if (payload?.Events is null || payload.Events.Count == 0)
            return NoContent();

        AnalyticsSession session;
        try
        {
            session = await _an.EnsureSessionAsync(HttpContext);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Analytics ingest could not ensure session.");
            return NoContent();
        }

        foreach (var raw in payload.Events)
        {
            try { Handle(session.SessionId, payload, raw); }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Failed to handle analytics event.");
            }
        }

        return NoContent();
    }

    // Fixed-window per-IP counter via IMemoryCache. Cheap and bounded; entries
    // expire with the window so the cache never grows unbounded.
    private bool AllowRequest()
    {
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var key = "an-beacon:" + ip;
        var count = _cache.GetOrCreate(key, e =>
        {
            e.AbsoluteExpirationRelativeToNow = Window;
            return new Counter();
        })!;
        return System.Threading.Interlocked.Increment(ref count.Hits) <= MaxIngestsPerWindow;
    }

    private sealed class Counter { public int Hits; }

    private void Handle(Guid sessionId, IngestPayload payload, JsonElement e)
    {
        var type = Str(e, "type");
        if (string.IsNullOrEmpty(type)) return;

        var occurredUtc = ParseTime(e);
        var path = Str(e, "path") ?? payload.Url;

        switch (type)
        {
            case "page_view":
                _an.EnqueuePageView(new AnalyticsPageView
                {
                    SessionId  = sessionId,
                    VisitedUtc = occurredUtc,
                    Path       = Trim(path, 2048) ?? "",
                    Url        = Trim(Str(e, "url"), 2048),
                    Title      = Trim(Str(e, "title"), 512),
                    Referrer   = Trim(Str(e, "referrer"), 2048),
                });
                _an.EnqueueEvent(MakeEvent(sessionId, occurredUtc, "page_view", path, e));
                break;

            case "page_unload":
                // Stored as a generic event  -  the visit row is already there.
                _an.EnqueueEvent(MakeEvent(sessionId, occurredUtc, "page_unload", path, e));
                break;

            case "perf":
                _an.EnqueuePerformance(new AnalyticsPerformance
                {
                    SessionId   = sessionId,
                    RecordedUtc = occurredUtc,
                    Path        = Trim(path, 2048),
                    Metric      = Trim(Str(e, "metric"), 32) ?? "?",
                    Value       = Num(e, "value"),
                    Rating      = Trim(Str(e, "rating"), 32),
                });
                break;

            case "error":
                _an.EnqueueError(new AnalyticsError
                {
                    SessionId   = sessionId,
                    OccurredUtc = occurredUtc,
                    Path        = Trim(path, 2048),
                    Source      = Trim(Str(e, "source"), 32) ?? "client",
                    Severity    = Trim(Str(e, "severity"), 32),
                    Message     = Trim(Str(e, "message"), 2048),
                    Stack       = Str(e, "stack"),
                    FileName    = Trim(Str(e, "fileName"), 2048),
                    Line        = NullableInt(e, "line"),
                    Column      = NullableInt(e, "column"),
                });
                break;

            case "click":
            case "scroll":
            case "mousemove":
            case "focus":
            case "blur":
            case "online":
            case "offline":
            case "visibility":
            case "resize":
            case "custom":
                _an.EnqueueEvent(MakeEvent(sessionId, occurredUtc, type, path, e));
                break;

            default:
                _an.EnqueueEvent(MakeEvent(sessionId, occurredUtc, type, path, e));
                break;
        }
    }

    private static AnalyticsEvent MakeEvent(Guid sid, DateTime utc, string type, string? path, JsonElement e)
    {
        return new AnalyticsEvent
        {
            SessionId     = sid,
            OccurredUtc   = utc,
            Type          = Trim(type, 32) ?? "?",
            Path          = Trim(path, 2048),
            TargetTag     = Trim(Str(e, "tag"), 64),
            TargetId      = Trim(Str(e, "id"), 256),
            TargetClass   = Trim(Str(e, "cls"), 512),
            TargetText    = Trim(Str(e, "text"), 512),
            TargetSelector= Trim(Str(e, "sel"), 1024),
            X             = NullableInt(e, "x"),
            Y             = NullableInt(e, "y"),
            Data          = e.GetRawText(),
        };
    }

    private static DateTime ParseTime(JsonElement e)
    {
        if (e.TryGetProperty("t", out var t) && t.ValueKind == JsonValueKind.Number && t.TryGetInt64(out var ms))
            return DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime;
        return DateTime.UtcNow;
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;

    private static int? NullableInt(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i)
            ? i : null;

    private static double Num(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d)
            ? d : 0;

    private static string? Trim(string? s, int max) =>
        string.IsNullOrEmpty(s) ? null : (s.Length > max ? s[..max] : s);
}
