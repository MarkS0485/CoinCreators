namespace Foundry.Core.Services.Build.Cloud;

/// <summary>
/// Bound from the <c>Reaper</c> config section. Configures the <see cref="FleetReaper"/>  -  the INDEPENDENT
/// cost-leak backstop that sweeps the cloud provider's live fleet (the real thing costing money) and reaps
/// boxes that no longer have a legitimate, in-window, enabled DB row backing them. It works even when the
/// <see cref="FarmScaler"/> or the DB is wrong, because the PROVIDER list  -  not the DB  -  is its source of truth.
///
/// GATED BY <c>Hyperstack:Enabled</c>: the reaper makes provider API calls, so it does NOTHING (no list, no
/// terminate) unless BOTH <see cref="Enabled"/> AND <see cref="HyperstackOptions.Enabled"/> are true. With the
/// shipped defaults Hyperstack is off, so the reaper is registered but every cycle returns immediately as a
/// no-op. <see cref="Enabled"/> defaults to TRUE so that the moment an operator turns Hyperstack on, the
/// cost backstop is already running; set it false to suppress the reaper specifically.
/// </summary>
public sealed class ReaperOptions
{
    public const string SectionName = "Reaper";

    /// <summary>
    /// Master switch for the reaper. Default <c>true</c>  -  but it is still gated behind <c>Hyperstack:Enabled</c>,
    /// so the reaper is OFF overall by default (Hyperstack ships disabled). Set false to disable the reaper
    /// even when Hyperstack is on (e.g. while debugging the scaler).
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Whether the reaper terminates ORPHAN / unknown boxes  -  those with NO matching enabled DB row. Default
    /// <c>true</c>. This is the cost-leak backstop's core behaviour, so it ships ON. Set false to suppress the
    /// reaping of no-DB-row boxes entirely (independent of environment)  -  the reaper then leaves any box it
    /// cannot tie to an enabled DB row (orphan-grace AND hard-cap predicates both spare it), while boxes that DO
    /// have a matching enabled row keep full normal treatment. The VANISHED-reconcile path (a DB row whose box
    /// is gone  -  DB cleanup only, no provider delete) is unaffected and stays on regardless.
    ///
    /// EFFECTIVE orphan-reaping is <c>ReapOrphans &amp;&amp; (!IsDevelopment || ReapOrphansInDev)</c>: even with
    /// this flag true, orphan reaping is SUPPRESSED in the Development environment (the developer's own build
    /// box has no DB row and would otherwise look like an orphan) unless <see cref="ReapOrphansInDev"/> overrides.
    /// </summary>
    public bool ReapOrphans { get; set; } = true;

    /// <summary>
    /// Explicit override that re-enables orphan/unknown-box reaping in the Development environment (default
    /// <c>false</c>). Only meaningful when <see cref="ReapOrphans"/> is also true. With the default false, a dev
    /// box (which has no DB row) is never issued a provider DELETE  -  neither by the orphan-grace nor the hard-cap
    /// predicate. Set true to make Development reap orphans exactly as production does.
    /// </summary>
    public bool ReapOrphansInDev { get; set; }

    /// <summary>
    /// The NAME PREFIX that identifies "our" build boxes at the provider. The provisioner names every box
    /// <c>forge-&lt;tier&gt;-&lt;shortid&gt;</c> (the agent id from <c>AgentIdentityFactory</c>), so the reaper
    /// keys off the box NAME  -  NOT labels, which the provider currently drops on create. Match
    /// <see cref="AgentIdentityFactory.NewAgentId"/>'s prefix; default <c>forge-</c>. Compared case-insensitively.
    /// </summary>
    public string BoxNamePrefix { get; set; } = "forge-";

    /// <summary>How often the reaper sweeps the provider fleet (seconds). Default 120; clamped to a 30s minimum.</summary>
    public int PollIntervalSeconds { get; set; } = 120;

    /// <summary>
    /// Grace (minutes) a LABELLED cloud box with NO matching enabled DB row may live before it is reaped as an
    /// ORPHAN, measured from its <c>created</c> label. Covers the legitimate window between a provider create
    /// and the DB upsert (and the box's agent dialling in). Default 15.
    /// </summary>
    public int OrphanGraceMinutes { get; set; } = 15;

    /// <summary>
    /// Hard runaway cap (minutes): ANY forge-build box older than this (by its <c>created</c> label) is
    /// terminated regardless of state  -  even one with a healthy enabled DB row. The last-line defence against
    /// a box that somehow never gets torn down. Default 360 (6 hours). A coin build is minutes; nothing
    /// legitimate runs this long.
    /// </summary>
    public int MaxLifetimeMinutes { get; set; } = 360;

    /// <summary>
    /// Hourly spend ALARM ceiling ($/hr). When the summed hourly cost of all live forge-build boxes exceeds
    /// this, the reaper logs an ALARM (error) with the breakdown. It does NOT kill healthy, in-budget, in-window
    /// paid boxes to enforce it  -  that would abort in-flight customer builds. The ceiling is a signal for the
    /// operator / the scaler to stop scaling up, not a killswitch. Default $4.00/hr.
    /// </summary>
    public decimal HourlySpendCeiling { get; set; } = 4.00m;

    /// <summary>The poll interval as a clamped <see cref="TimeSpan"/> (30s floor).</summary>
    public TimeSpan PollInterval => TimeSpan.FromSeconds(Math.Max(30, PollIntervalSeconds));

    /// <summary>The orphan grace as a <see cref="TimeSpan"/> (never negative).</summary>
    public TimeSpan OrphanGrace => TimeSpan.FromMinutes(Math.Max(0, OrphanGraceMinutes));

    /// <summary>The hard lifetime cap as a <see cref="TimeSpan"/> (never negative).</summary>
    public TimeSpan MaxLifetime => TimeSpan.FromMinutes(Math.Max(0, MaxLifetimeMinutes));
}
