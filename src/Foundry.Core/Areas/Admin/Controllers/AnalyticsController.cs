using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Foundry.Core.Data;
using Foundry.Core.Models.Analytics;

namespace Foundry.Core.Areas.Admin.Controllers;

[Area("Admin")]
[Authorize(Roles = "Admin")]
public class AnalyticsController : Controller
{
    private readonly AppDbContext _db;
    private readonly UserManager<IdentityUser> _users;

    public AnalyticsController(AppDbContext db, UserManager<IdentityUser> users)
    {
        _db    = db;
        _users = users;
    }

    /// <summary>Top-level dashboard  -  KPI tiles, traffic chart, browser/OS breakdown, top errors.</summary>
    public async Task<IActionResult> Index(int days = 7)
    {
        days = Math.Clamp(days, 1, 90);
        var since = DateTime.UtcNow.AddDays(-days);

        var sessions  = await _db.AnalyticsSessions.Where(s => s.StartedUtc >= since).ToListAsync();
        var requests  = await _db.AnalyticsRequests.Where(r => r.StartedUtc >= since).ToListAsync();
        var errorsSrv = requests.Count(r => r.StatusCode >= 500 || r.ExceptionType != null);
        var errorsCli = await _db.AnalyticsErrors.CountAsync(e => e.OccurredUtc >= since);
        var logins    = await _db.AnalyticsLogins.Where(l => l.OccurredUtc >= since).ToListAsync();

        var vm = new AnalyticsDashboardVm
        {
            Days            = days,
            Since           = since,
            TotalSessions   = sessions.Count,
            UniqueUsers     = sessions.Where(s => s.UserId != null).Select(s => s.UserId).Distinct().Count(),
            AnonymousVisits = sessions.Count(s => s.UserId == null),
            TotalRequests   = requests.Count,
            AvgRequestMs    = requests.Count == 0 ? 0 : requests.Average(r => r.DurationMs),
            P95RequestMs    = Percentile(requests.Select(r => r.DurationMs).ToList(), 0.95),
            ServerErrors    = errorsSrv,
            ClientErrors    = errorsCli,
            LoginSuccess    = logins.Count(l => l.Event == "LoginSuccess"),
            LoginFailed     = logins.Count(l => l.Event == "LoginFailed"),
            BotSessions     = sessions.Count(s => s.IsBot),

            TrafficByDay = requests
                .GroupBy(r => r.StartedUtc.Date)
                .OrderBy(g => g.Key)
                .Select(g => new ChartPoint(g.Key.ToString("yyyy-MM-dd"), g.Count()))
                .ToList(),

            BrowserBreakdown = sessions
                .GroupBy(s => s.BrowserName ?? "Unknown")
                .OrderByDescending(g => g.Count())
                .Select(g => new ChartPoint(g.Key, g.Count()))
                .ToList(),

            OsBreakdown = sessions
                .GroupBy(s => s.OsName ?? "Unknown")
                .OrderByDescending(g => g.Count())
                .Select(g => new ChartPoint(g.Key, g.Count()))
                .ToList(),

            DeviceBreakdown = sessions
                .GroupBy(s => s.DeviceType ?? "Unknown")
                .OrderByDescending(g => g.Count())
                .Select(g => new ChartPoint(g.Key, g.Count()))
                .ToList(),

            CountryBreakdown = sessions
                .GroupBy(s => s.Country ?? "Unknown")
                .OrderByDescending(g => g.Count())
                .Take(10)
                .Select(g => new ChartPoint(g.Key, g.Count()))
                .ToList(),

            StatusBreakdown = requests
                .GroupBy(r => StatusBucket(r.StatusCode))
                .OrderBy(g => g.Key)
                .Select(g => new ChartPoint(g.Key, g.Count()))
                .ToList(),

            TopPaths = requests
                .GroupBy(r => r.Path)
                .OrderByDescending(g => g.Count())
                .Take(15)
                .Select(g => new TopPathRow(g.Key, g.Count(), g.Average(r => r.DurationMs)))
                .ToList(),

            SlowestPaths = requests
                .GroupBy(r => r.Path)
                .Where(g => g.Count() >= 3)
                .OrderByDescending(g => g.Average(r => r.DurationMs))
                .Take(10)
                .Select(g => new TopPathRow(g.Key, g.Count(), g.Average(r => r.DurationMs)))
                .ToList(),

            RecentErrors = requests
                .Where(r => r.StatusCode >= 500 || r.ExceptionType != null)
                .OrderByDescending(r => r.StartedUtc)
                .Take(15)
                .ToList(),
        };

        ViewData["Title"]      = "Analytics";
        ViewData["ActivePage"] = "Analytics";
        return View(vm);
    }

    public async Task<IActionResult> Sessions(int days = 7, string? userId = null, string? q = null, int page = 1)
    {
        days = Math.Clamp(days, 1, 90);
        page = Math.Max(1, page);
        const int pageSize = 25;

        var since = DateTime.UtcNow.AddDays(-days);
        var query = _db.AnalyticsSessions
            .Where(s => s.StartedUtc >= since)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(userId))
            query = query.Where(s => s.UserId == userId);
        if (!string.IsNullOrWhiteSpace(q))
            query = query.Where(s =>
                (s.UserName != null && s.UserName.Contains(q)) ||
                (s.IpAddress != null && s.IpAddress.Contains(q)) ||
                (s.BrowserName != null && s.BrowserName.Contains(q)) ||
                (s.LandingPath != null && s.LandingPath.Contains(q)));

        var total = await query.CountAsync();
        var rows = await query
            .OrderByDescending(s => s.StartedUtc)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        ViewData["Title"]      = "Sessions";
        ViewData["ActivePage"] = "Analytics";
        return View(new SessionsVm
        {
            Days     = days,
            Q        = q,
            UserId   = userId,
            Page     = page,
            PageSize = pageSize,
            Total    = total,
            Sessions = rows,
        });
    }

    public async Task<IActionResult> Session(Guid id)
    {
        var session = await _db.AnalyticsSessions.FirstOrDefaultAsync(s => s.SessionId == id);
        if (session is null) return NotFound();

        var requests = await _db.AnalyticsRequests
            .Where(r => r.SessionId == id).OrderBy(r => r.StartedUtc).ToListAsync();
        var pageViews = await _db.AnalyticsPageViews
            .Where(p => p.SessionId == id).OrderBy(p => p.VisitedUtc).ToListAsync();
        var events = await _db.AnalyticsEvents
            .Where(e => e.SessionId == id).OrderBy(e => e.OccurredUtc).Take(5000).ToListAsync();
        var errors = await _db.AnalyticsErrors
            .Where(e => e.SessionId == id).OrderBy(e => e.OccurredUtc).ToListAsync();
        var perfs = await _db.AnalyticsPerformances
            .Where(p => p.SessionId == id).OrderBy(p => p.RecordedUtc).ToListAsync();
        var logins = await _db.AnalyticsLogins
            .Where(l => l.SessionId == id).OrderBy(l => l.OccurredUtc).ToListAsync();

        ViewData["Title"]      = "Session " + id.ToString()[..8];
        ViewData["ActivePage"] = "Analytics";
        return View(new SessionDetailVm
        {
            Session    = session,
            Requests   = requests,
            PageViews  = pageViews,
            Events     = events,
            Errors     = errors,
            Performance = perfs,
            Logins     = logins,
        });
    }

    /// <summary>
    /// No-arg overload: shows a picker of recent sessions that have at least one
    /// recorded event. Lets an admin land on the Replay page from the sidebar
    /// without already knowing a session id. The single-arg overload below is
    /// the actual replay player.
    /// </summary>
    public async Task<IActionResult> Replay(Guid? id, int days = 7)
    {
        if (id.HasValue)
        {
            var session = await _db.AnalyticsSessions.FirstOrDefaultAsync(s => s.SessionId == id.Value);
            if (session is null) return NotFound();

            ViewData["Title"]      = "Replay";
            ViewData["ActivePage"] = "Analytics";
            return View(session);
        }

        days = Math.Clamp(days, 1, 90);
        var since = DateTime.UtcNow.AddDays(-days);

        // Sessions with at least one recorded event, most recent first.
        var withEvents = await _db.AnalyticsEvents
            .Where(e => e.OccurredUtc >= since)
            .GroupBy(e => e.SessionId)
            .Select(g => new { SessionId = g.Key, EventCount = g.Count(), Latest = g.Max(x => x.OccurredUtc) })
            .OrderByDescending(x => x.Latest)
            .Take(50)
            .ToListAsync();

        var ids = withEvents.Select(x => x.SessionId).ToList();
        var sessions = await _db.AnalyticsSessions
            .Where(s => ids.Contains(s.SessionId))
            .ToDictionaryAsync(s => s.SessionId);

        var rows = withEvents
            .Where(x => sessions.ContainsKey(x.SessionId))
            .Select(x => new ReplayPickerRow(sessions[x.SessionId], x.EventCount))
            .ToList();

        ViewData["Title"]      = "Replay";
        ViewData["ActivePage"] = "Analytics";
        return View("ReplayPicker", new ReplayPickerVm { Days = days, Rows = rows });
    }

    [ActionName("User")]
    public async Task<IActionResult> UserDetail(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return NotFound();

        var user = await _users.FindByIdAsync(id);
        if (user is null) return NotFound();

        var roles = await _users.GetRolesAsync(user);

        var sessions = await _db.AnalyticsSessions
            .Where(s => s.UserId == id)
            .OrderByDescending(s => s.StartedUtc)
            .Take(500)
            .ToListAsync();

        var loginCount = await _db.AnalyticsLogins
            .CountAsync(l => l.UserId == id && l.Event == "LoginSuccess");

        var vm = new UserAnalyticsVm
        {
            UserId          = id,
            Email           = user.Email ?? user.UserName ?? "(no email)",
            UserName        = user.UserName,
            Roles           = roles.ToList(),
            EmailConfirmed  = user.EmailConfirmed,
            LockoutEnd      = user.LockoutEnd,
            Sessions        = sessions,
            TotalSessions   = sessions.Count,
            TotalPageViews  = sessions.Sum(s => s.TotalPageViews),
            TotalEvents     = sessions.Sum(s => s.TotalEvents),
            TotalRequests   = sessions.Sum(s => s.TotalRequests),
            TotalErrors     = sessions.Sum(s => s.TotalErrors),
            LoginSuccesses  = loginCount,
            FirstSeenUtc    = sessions.Count == 0 ? null : sessions.Min(s => s.StartedUtc),
            LastSeenUtc     = sessions.Count == 0 ? null : sessions.Max(s => s.LastSeenUtc),
            DistinctBrowsers = sessions.Where(s => s.BrowserName != null).Select(s => s.BrowserName!).Distinct().OrderBy(x => x).ToList(),
            DistinctOs       = sessions.Where(s => s.OsName != null).Select(s => s.OsName!).Distinct().OrderBy(x => x).ToList(),
            DistinctDevices  = sessions.Where(s => s.DeviceType != null).Select(s => s.DeviceType!).Distinct().OrderBy(x => x).ToList(),
            DistinctCountries = sessions.Where(s => s.Country != null).Select(s => s.Country!).Distinct().OrderBy(x => x).ToList(),
        };

        ViewData["Title"]      = "User analytics  -  " + vm.Email;
        ViewData["ActivePage"] = "Analytics";
        return View(vm);
    }

    /// <summary>JSON timeline used by the replay UI. Admin-only via the controller authorize.</summary>
    [HttpGet]
    public async Task<IActionResult> Timeline(Guid id)
    {
        var session = await _db.AnalyticsSessions.FirstOrDefaultAsync(s => s.SessionId == id);
        if (session is null) return NotFound();

        var events = await _db.AnalyticsEvents
            .Where(e => e.SessionId == id)
            .OrderBy(e => e.OccurredUtc)
            .Take(20_000)
            .Select(e => new {
                t = e.OccurredUtc,
                type = e.Type,
                path = e.Path,
                tag = e.TargetTag,
                id = e.TargetId,
                cls = e.TargetClass,
                text = e.TargetText,
                sel = e.TargetSelector,
                x = e.X,
                y = e.Y,
                data = e.Data,
            })
            .ToListAsync();

        return Json(new {
            session = new {
                id = session.SessionId,
                started = session.StartedUtc,
                ended = session.EndedUtc ?? session.LastSeenUtc,
                ua = session.UserAgent,
                viewport = new { w = session.ViewportW, h = session.ViewportH },
            },
            events,
        });
    }

    public async Task<IActionResult> Errors(int days = 7)
    {
        days = Math.Clamp(days, 1, 90);
        var since = DateTime.UtcNow.AddDays(-days);

        var server = await _db.AnalyticsRequests
            .Where(r => r.StartedUtc >= since && (r.StatusCode >= 500 || r.ExceptionType != null))
            .OrderByDescending(r => r.StartedUtc)
            .Take(500)
            .ToListAsync();
        var client = await _db.AnalyticsErrors
            .Where(e => e.OccurredUtc >= since)
            .OrderByDescending(e => e.OccurredUtc)
            .Take(500)
            .ToListAsync();

        ViewData["Title"]      = "Errors";
        ViewData["ActivePage"] = "Analytics";
        return View(new ErrorsVm
        {
            Days   = days,
            Server = server,
            Client = client,
        });
    }

    public async Task<IActionResult> Logins(int days = 30)
    {
        days = Math.Clamp(days, 1, 365);
        var since = DateTime.UtcNow.AddDays(-days);

        var logins = await _db.AnalyticsLogins
            .Where(l => l.OccurredUtc >= since)
            .OrderByDescending(l => l.OccurredUtc)
            .Take(2000)
            .ToListAsync();

        ViewData["Title"]      = "Login Audit";
        ViewData["ActivePage"] = "Analytics";
        return View(new LoginsVm { Days = days, Logins = logins });
    }

    public async Task<IActionResult> Performance(int days = 7)
    {
        days = Math.Clamp(days, 1, 90);
        var since = DateTime.UtcNow.AddDays(-days);

        var perfs = await _db.AnalyticsPerformances
            .Where(p => p.RecordedUtc >= since)
            .ToListAsync();

        var requests = await _db.AnalyticsRequests
            .Where(r => r.StartedUtc >= since)
            .ToListAsync();

        ViewData["Title"]      = "Performance";
        ViewData["ActivePage"] = "Analytics";

        var perfByMetric = perfs.GroupBy(p => p.Metric).Select(g => new MetricSummary(
            g.Key,
            g.Count(),
            g.Average(p => p.Value),
            Percentile(g.Select(p => p.Value).ToList(), 0.5),
            Percentile(g.Select(p => p.Value).ToList(), 0.95)
        )).OrderBy(m => m.Metric).ToList();

        var serverByDay = requests
            .GroupBy(r => r.StartedUtc.Date)
            .OrderBy(g => g.Key)
            .Select(g => new ChartPoint(g.Key.ToString("yyyy-MM-dd"), (int)g.Average(r => r.DurationMs)))
            .ToList();

        return View(new PerformanceVm
        {
            Days         = days,
            PerfByMetric = perfByMetric,
            ServerByDay  = serverByDay,
        });
    }

    // ---- helpers ----------------------------------------------------------

    private static string StatusBucket(int code) =>
        code switch
        {
            < 200 => "1xx",
            < 300 => "2xx",
            < 400 => "3xx",
            < 500 => "4xx",
            _     => "5xx",
        };

    private static double Percentile(IReadOnlyList<long> values, double p)
    {
        if (values.Count == 0) return 0;
        var sorted = values.OrderBy(v => v).ToList();
        var idx = (int)Math.Ceiling(p * sorted.Count) - 1;
        return sorted[Math.Clamp(idx, 0, sorted.Count - 1)];
    }

    private static double Percentile(IReadOnlyList<double> values, double p)
    {
        if (values.Count == 0) return 0;
        var sorted = values.OrderBy(v => v).ToList();
        var idx = (int)Math.Ceiling(p * sorted.Count) - 1;
        return sorted[Math.Clamp(idx, 0, sorted.Count - 1)];
    }
}

// ---- ViewModels -----------------------------------------------------------

public record ChartPoint(string Label, int Value);
public record TopPathRow(string Path, int Count, double AvgMs);
public record MetricSummary(string Metric, int Count, double Mean, double P50, double P95);

public class AnalyticsDashboardVm
{
    public int Days { get; set; }
    public DateTime Since { get; set; }
    public int TotalSessions { get; set; }
    public int UniqueUsers { get; set; }
    public int AnonymousVisits { get; set; }
    public int TotalRequests { get; set; }
    public double AvgRequestMs { get; set; }
    public double P95RequestMs { get; set; }
    public int ServerErrors { get; set; }
    public int ClientErrors { get; set; }
    public int LoginSuccess { get; set; }
    public int LoginFailed { get; set; }
    public int BotSessions { get; set; }

    public List<ChartPoint> TrafficByDay { get; set; } = new();
    public List<ChartPoint> BrowserBreakdown { get; set; } = new();
    public List<ChartPoint> OsBreakdown { get; set; } = new();
    public List<ChartPoint> DeviceBreakdown { get; set; } = new();
    public List<ChartPoint> CountryBreakdown { get; set; } = new();
    public List<ChartPoint> StatusBreakdown { get; set; } = new();
    public List<TopPathRow> TopPaths { get; set; } = new();
    public List<TopPathRow> SlowestPaths { get; set; } = new();
    public List<AnalyticsRequest> RecentErrors { get; set; } = new();
}

public class ReplayPickerVm
{
    public int Days { get; set; }
    public List<ReplayPickerRow> Rows { get; set; } = new();
}

public record ReplayPickerRow(AnalyticsSession Session, int EventCount);

public class UserAnalyticsVm
{
    public string UserId { get; set; } = "";
    public string Email { get; set; } = "";
    public string? UserName { get; set; }
    public List<string> Roles { get; set; } = new();
    public bool EmailConfirmed { get; set; }
    public DateTimeOffset? LockoutEnd { get; set; }

    public int TotalSessions { get; set; }
    public int TotalPageViews { get; set; }
    public int TotalEvents { get; set; }
    public int TotalRequests { get; set; }
    public int TotalErrors { get; set; }
    public int LoginSuccesses { get; set; }
    public DateTime? FirstSeenUtc { get; set; }
    public DateTime? LastSeenUtc { get; set; }

    public List<string> DistinctBrowsers { get; set; } = new();
    public List<string> DistinctOs { get; set; } = new();
    public List<string> DistinctDevices { get; set; } = new();
    public List<string> DistinctCountries { get; set; } = new();

    public List<AnalyticsSession> Sessions { get; set; } = new();
}

public class SessionsVm
{
    public int Days { get; set; }
    public string? Q { get; set; }
    public string? UserId { get; set; }
    public int Page { get; set; }
    public int PageSize { get; set; }
    public int Total { get; set; }
    public List<AnalyticsSession> Sessions { get; set; } = new();
}

public class SessionDetailVm
{
    public AnalyticsSession Session { get; set; } = default!;
    public List<AnalyticsRequest> Requests { get; set; } = new();
    public List<AnalyticsPageView> PageViews { get; set; } = new();
    public List<AnalyticsEvent> Events { get; set; } = new();
    public List<AnalyticsError> Errors { get; set; } = new();
    public List<AnalyticsPerformance> Performance { get; set; } = new();
    public List<AnalyticsLogin> Logins { get; set; } = new();
}

public class ErrorsVm
{
    public int Days { get; set; }
    public List<AnalyticsRequest> Server { get; set; } = new();
    public List<AnalyticsError> Client { get; set; } = new();
}

public class LoginsVm
{
    public int Days { get; set; }
    public List<AnalyticsLogin> Logins { get; set; } = new();
}

public class PerformanceVm
{
    public int Days { get; set; }
    public List<MetricSummary> PerfByMetric { get; set; } = new();
    public List<ChartPoint> ServerByDay { get; set; } = new();
}
