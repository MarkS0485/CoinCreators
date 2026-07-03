using System.ComponentModel.DataAnnotations;

namespace Foundry.Core.Models.Analytics;

/// <summary>
/// One per visitor session. Cookie-tracked (an anonymous id), promoted to a
/// signed-in user once they authenticate. Lifetime is bounded by a sliding
/// inactivity window enforced in the middleware.
/// </summary>
public class AnalyticsSession
{
    [Key]
    public Guid SessionId { get; set; } = Guid.NewGuid();

    public DateTime StartedUtc  { get; set; }
    public DateTime LastSeenUtc { get; set; }
    public DateTime? EndedUtc   { get; set; }

    /// <summary>Identity user id once known. Null until the user signs in.</summary>
    [MaxLength(450)] public string? UserId   { get; set; }
    [MaxLength(256)] public string? UserName { get; set; }

    /// <summary>
    /// Long-lived per-browser id from the <c>foundry_an_vid</c> cookie. Survives session
    /// expiry, so a returning anonymous visitor keeps the same VisitorId across
    /// multiple AnalyticsSession rows. Used to backfill UserId on prior anon sessions
    /// once the visitor signs in.
    /// </summary>
    public Guid? VisitorId { get; set; }

    [MaxLength(45)]  public string? IpAddress      { get; set; }
    [MaxLength(512)] public string? UserAgent      { get; set; }
    [MaxLength(64)]  public string? BrowserName    { get; set; }
    [MaxLength(32)]  public string? BrowserVersion { get; set; }
    [MaxLength(64)]  public string? OsName         { get; set; }
    [MaxLength(32)]  public string? OsVersion      { get; set; }
    [MaxLength(32)]  public string? DeviceType     { get; set; } // mobile/tablet/desktop/bot

    [MaxLength(64)]  public string? Country  { get; set; }
    [MaxLength(64)]  public string? Timezone { get; set; }
    [MaxLength(32)]  public string? Language { get; set; }
    [MaxLength(2048)] public string? Referrer    { get; set; }
    [MaxLength(2048)] public string? LandingPath { get; set; }

    public int ScreenW   { get; set; }
    public int ScreenH   { get; set; }
    public int ViewportW { get; set; }
    public int ViewportH { get; set; }

    public int TotalRequests   { get; set; }
    public int TotalPageViews  { get; set; }
    public int TotalEvents     { get; set; }
    public int TotalErrors     { get; set; }
    public int TotalLoginFails { get; set; }
    public long DurationMs     { get; set; }

    public bool IsAuthenticated { get; set; }
    public bool IsBot           { get; set; }
}

/// <summary>Every server-side HTTP request  -  method, path, status, timing, user, IP.</summary>
public class AnalyticsRequest
{
    public long Id { get; set; }

    public Guid SessionId { get; set; }

    public DateTime StartedUtc { get; set; }
    public long DurationMs     { get; set; }

    [MaxLength(10)]   public string  Method      { get; set; } = "";
    [MaxLength(2048)] public string  Path        { get; set; } = "";
    [MaxLength(2048)] public string? QueryString { get; set; }
    [MaxLength(128)]  public string? Area        { get; set; }
    [MaxLength(128)]  public string? Controller  { get; set; }
    [MaxLength(128)]  public string? Action      { get; set; }

    public int  StatusCode    { get; set; }
    public long BytesReceived { get; set; }
    public long BytesSent     { get; set; }

    [MaxLength(45)]   public string? IpAddress { get; set; }
    [MaxLength(512)]  public string? UserAgent { get; set; }
    [MaxLength(450)]  public string? UserId    { get; set; }
    [MaxLength(2048)] public string? Referrer  { get; set; }
    [MaxLength(128)]  public string? ContentType { get; set; }
    [MaxLength(128)]  public string? TraceId   { get; set; }

    [MaxLength(256)]  public string? ExceptionType    { get; set; }
    [MaxLength(2048)] public string? ExceptionMessage { get; set; }
    public string? ExceptionStack { get; set; }
}

/// <summary>Client-recorded page view. Closed (with duration / scroll / clicks) on unload.</summary>
public class AnalyticsPageView
{
    public long Id { get; set; }
    public Guid SessionId { get; set; }

    public DateTime VisitedUtc { get; set; }
    public DateTime? LeftUtc   { get; set; }
    public long DurationMs     { get; set; }

    [MaxLength(2048)] public string Path    { get; set; } = "";
    [MaxLength(2048)] public string? Url    { get; set; }
    [MaxLength(512)]  public string? Title  { get; set; }
    [MaxLength(2048)] public string? Referrer { get; set; }

    public int ScrollMaxPct { get; set; }
    public int ClickCount   { get; set; }
    public int KeyCount     { get; set; }
}

/// <summary>
/// Generic time-stamped client event  -  used both for the activity timeline
/// (clicks, scrolls, focus, visibility) and for the session replay stream.
/// </summary>
public class AnalyticsEvent
{
    public long Id { get; set; }
    public Guid SessionId { get; set; }

    public DateTime OccurredUtc { get; set; }

    [MaxLength(32)]   public string Type { get; set; } = "";
    [MaxLength(2048)] public string? Path { get; set; }

    [MaxLength(64)]   public string? TargetTag    { get; set; }
    [MaxLength(256)]  public string? TargetId     { get; set; }
    [MaxLength(512)]  public string? TargetClass  { get; set; }
    [MaxLength(512)]  public string? TargetText   { get; set; }
    [MaxLength(1024)] public string? TargetSelector { get; set; }

    public int? X { get; set; }
    public int? Y { get; set; }

    public string? Data { get; set; }
}

/// <summary>Performance timing  -  Web Vitals + Navigation Timing API.</summary>
public class AnalyticsPerformance
{
    public long Id { get; set; }
    public Guid SessionId { get; set; }

    public DateTime RecordedUtc { get; set; }
    [MaxLength(2048)] public string? Path { get; set; }

    [MaxLength(32)] public string Metric { get; set; } = "";
    public double Value { get; set; }
    [MaxLength(32)] public string? Rating { get; set; }
}

/// <summary>Client-side error (window.onerror / unhandledrejection / console.error).</summary>
public class AnalyticsError
{
    public long Id { get; set; }
    public Guid SessionId { get; set; }

    public DateTime OccurredUtc { get; set; }
    [MaxLength(2048)] public string? Path { get; set; }
    [MaxLength(32)]   public string  Source  { get; set; } = "";
    [MaxLength(32)]   public string? Severity { get; set; }

    [MaxLength(2048)]                  public string? Message  { get; set; }
    public string? Stack { get; set; }
    [MaxLength(2048)]                  public string? FileName { get; set; }
    public int? Line { get; set; }
    public int? Column { get; set; }
}

/// <summary>Login / logout / register / lockout audit row.</summary>
public class AnalyticsLogin
{
    public long Id { get; set; }
    public Guid? SessionId { get; set; }

    public DateTime OccurredUtc { get; set; }
    [MaxLength(64)]   public string Event { get; set; } = "";
    [MaxLength(256)]  public string? AttemptedEmail { get; set; }
    [MaxLength(450)]  public string? UserId { get; set; }
    [MaxLength(256)]  public string? Reason { get; set; }
    [MaxLength(45)]   public string? IpAddress { get; set; }
    [MaxLength(512)]  public string? UserAgent { get; set; }
}
