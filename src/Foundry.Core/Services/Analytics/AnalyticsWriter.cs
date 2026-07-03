using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Foundry.Core.Data;
using Foundry.Core.Models.Analytics;

namespace Foundry.Core.Services.Analytics;

/// <summary>
/// Drains all the analytics channels in parallel, batches rows, and flushes
/// them to the database. Also rolls up session counters and applies pending
/// user-id promotions on a slow timer. One hosted instance, lives for the
/// lifetime of the app.
/// </summary>
public sealed class AnalyticsWriter : BackgroundService
{
    private readonly AnalyticsService _svc;
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<AnalyticsWriter> _log;

    private const int  BatchSize   = 200;
    private const int  MaxBusyRetries = 5;
    private static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RollupInterval = TimeSpan.FromSeconds(15);

    public AnalyticsWriter(IAnalyticsService svc, IServiceScopeFactory scopes, ILogger<AnalyticsWriter> log)
    {
        _svc    = (AnalyticsService)svc;
        _scopes = scopes;
        _log    = log;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var tasks = new[]
        {
            DrainAsync(_svc.Requests.Reader,     SaveBatchAsync,         stoppingToken),
            DrainAsync(_svc.PageViews.Reader,    SaveBatchAsync,         stoppingToken),
            DrainAsync(_svc.Events.Reader,       SaveBatchAsync,         stoppingToken),
            DrainAsync(_svc.Performances.Reader, SaveBatchAsync,         stoppingToken),
            DrainAsync(_svc.Errors.Reader,       SaveBatchAsync,         stoppingToken),
            DrainAsync(_svc.Logins.Reader,       SaveBatchAsync,         stoppingToken),
            RollupLoopAsync(stoppingToken),
        };
        return Task.WhenAll(tasks);
    }

    private async Task DrainAsync<T>(
        System.Threading.Channels.ChannelReader<T> reader,
        Func<List<T>, CancellationToken, Task> save,
        CancellationToken ct)
        where T : class
    {
        var buffer = new List<T>(BatchSize);
        var nextFlush = DateTime.UtcNow + FlushInterval;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                // Wait for at least one row, then drain greedily up to BatchSize.
                if (await reader.WaitToReadAsync(ct))
                {
                    while (buffer.Count < BatchSize && reader.TryRead(out var item))
                        buffer.Add(item);
                }

                if (buffer.Count >= BatchSize || DateTime.UtcNow >= nextFlush)
                {
                    if (buffer.Count > 0)
                    {
                        await save(buffer, ct);
                        buffer.Clear();
                    }
                    nextFlush = DateTime.UtcNow + FlushInterval;
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _log.LogError(ex, "Analytics drain failed for {Type}. Discarding {Count} rows.", typeof(T).Name, buffer.Count);
                buffer.Clear();
                try { await Task.Delay(TimeSpan.FromSeconds(2), ct); } catch { }
            }
        }

        if (buffer.Count > 0)
        {
            try { await save(buffer, ct); } catch { /* shutdown  -  swallow */ }
        }
    }

    private async Task SaveBatchAsync<T>(List<T> batch, CancellationToken ct) where T : class
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.AddRange(batch);
        await SaveWithBusyRetryAsync(db, ct);
    }

    /// <summary>
    /// SaveChanges with a short retry on transient SQLite contention. WAL is on,
    /// but the request path, the build/payment workers and this writer can still
    /// collide on a write lock; SQLITE_BUSY (5) / SQLITE_LOCKED (6) surface inside
    /// a <see cref="DbUpdateException"/>. We back off briefly and retry rather than
    /// crash the drain loop and drop the whole batch.
    /// </summary>
    private async Task SaveWithBusyRetryAsync(AppDbContext db, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await db.SaveChangesAsync(ct);
                return;
            }
            catch (DbUpdateException ex) when (attempt < MaxBusyRetries && IsTransientSqlite(ex))
            {
                var delay = TimeSpan.FromMilliseconds(50 * attempt);
                _log.LogDebug(ex, "SQLite busy on analytics flush (attempt {Attempt}); retrying in {Delay}ms.", attempt, delay.TotalMilliseconds);
                await Task.Delay(delay, ct);
            }
        }
    }

    private static bool IsTransientSqlite(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (e is SqliteException sqlite &&
                (sqlite.SqliteErrorCode == 5 /* SQLITE_BUSY */ || sqlite.SqliteErrorCode == 6 /* SQLITE_LOCKED */))
            {
                return true;
            }
        }
        return false;
    }

    private async Task RollupLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(RollupInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
                await RollupOnceAsync(ct);
        }
        catch (OperationCanceledException) { /* normal */ }
    }

    /// <summary>
    /// Flush pending session touches and user-id promotions, and recompute the
    /// roll-up counters (TotalRequests/PageViews/Events/Errors/LoginFails) so
    /// the admin dashboard always has fresh aggregates without joining every time.
    /// </summary>
    private async Task RollupOnceAsync(CancellationToken ct)
    {
        try
        {
            var touches = _svc.Touches.ToArray();
            _svc.Touches.Clear();
            var promotions = _svc.UserPromotions.ToArray();
            _svc.UserPromotions.Clear();

            if (touches.Length == 0 && promotions.Length == 0) return;

            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            var ids = touches.Select(t => t.Key).Concat(promotions.Select(p => p.Key)).Distinct().ToList();
            if (ids.Count == 0) return;

            var sessions = await db.AnalyticsSessions
                .Where(s => ids.Contains(s.SessionId))
                .ToListAsync(ct);

            var touchMap = touches.ToDictionary(t => t.Key, t => t.Value);
            var promoMap = promotions.ToDictionary(p => p.Key, p => p.Value);

            foreach (var s in sessions)
            {
                if (touchMap.TryGetValue(s.SessionId, out var lastSeen) && lastSeen > s.LastSeenUtc)
                {
                    s.LastSeenUtc = lastSeen;
                    s.DurationMs  = (long)(s.LastSeenUtc - s.StartedUtc).TotalMilliseconds;
                }
                if (promoMap.TryGetValue(s.SessionId, out var p) && string.IsNullOrEmpty(s.UserId))
                {
                    s.UserId          = p.UserId;
                    s.UserName        = p.UserName;
                    s.IsAuthenticated = true;
                }

                // Recompute counters from the recorded streams.
                s.TotalRequests   = await db.AnalyticsRequests.CountAsync(r => r.SessionId == s.SessionId, ct);
                s.TotalPageViews  = await db.AnalyticsPageViews.CountAsync(p => p.SessionId == s.SessionId, ct);
                s.TotalEvents     = await db.AnalyticsEvents.CountAsync(e => e.SessionId == s.SessionId, ct);
                s.TotalErrors     = await db.AnalyticsErrors.CountAsync(e => e.SessionId == s.SessionId, ct);
                s.TotalLoginFails = await db.AnalyticsLogins.CountAsync(l => l.SessionId == s.SessionId && l.Event == "LoginFailed", ct);
            }

            await SaveWithBusyRetryAsync(db, ct);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Analytics rollup failed.");
        }
    }
}
