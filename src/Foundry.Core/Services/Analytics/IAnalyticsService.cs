using Microsoft.AspNetCore.Http;
using Foundry.Core.Models.Analytics;

namespace Foundry.Core.Services.Analytics;

/// <summary>
/// Faade for the analytics pipeline. All recording methods are fire-and-forget  -
/// they enqueue onto an in-memory channel that the <c>AnalyticsWriter</c>
/// hosted service drains and flushes to the database in batches. Request-path
/// callers therefore never block on the database.
/// </summary>
public interface IAnalyticsService
{
    /// <summary>
    /// Ensure the current HTTP context is associated with an analytics session.
    /// On first request a row is inserted and a cookie is set; subsequent
    /// requests reuse the cookie. The session is also placed in
    /// <see cref="HttpContext.Items"/> under the key <c>AnalyticsSession</c>.
    /// </summary>
    Task<AnalyticsSession> EnsureSessionAsync(HttpContext ctx, CancellationToken ct = default);

    /// <summary>Touch <c>LastSeenUtc</c> for a session id. Buffered, not awaited.</summary>
    void TouchSession(Guid sessionId, DateTime utcNow);

    void EnqueueRequest    (AnalyticsRequest req);
    void EnqueuePageView   (AnalyticsPageView pv);
    void EnqueueEvent      (AnalyticsEvent ev);
    void EnqueuePerformance(AnalyticsPerformance perf);
    void EnqueueError      (AnalyticsError err);
    void EnqueueLogin      (AnalyticsLogin login);

    /// <summary>Promote the in-memory session to a signed-in user.</summary>
    void MarkSessionUser(Guid sessionId, string userId, string userName);

    /// <summary>
    /// Backfill <c>UserId</c>/<c>UserName</c>/<c>IsAuthenticated</c> on every prior
    /// anonymous AnalyticsSession (UserId IS NULL) for the given visitor cookie,
    /// limited to the last 90 days. Returns the number of rows linked.
    /// </summary>
    Task<int> BackfillVisitorAsync(Guid visitorId, string userId, string userName, CancellationToken ct = default);

    /// <summary>
    /// Most recent UserId previously attributed to this visitor cookie, if any.
    /// Used by sign-in to detect when a different user is signing in on the same
    /// browser, so the visitor cookie can be rotated rather than glued to the
    /// previous user's lineage.
    /// </summary>
    Task<string?> GetLastUserIdForVisitorAsync(Guid visitorId, CancellationToken ct = default);

    /// <summary>Issue a fresh <c>foundry_an_vid</c> cookie. Returns the new id.</summary>
    Guid RotateVisitorCookie(HttpContext ctx);
}
