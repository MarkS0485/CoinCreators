namespace Foundry.Core.Services.Build.Cloud;

/// <summary>
/// Bound from the <c>Backfill</c> config section. Configures the <see cref="BackfillScheduler"/>  -  the
/// opportunistic, best-effort maintenance scheduler that rides a PAID cloud box's idle, already-paid-for
/// time to do useful housekeeping (publish the base bundle, refresh trees, smoke tests, ...).
///
/// INERT BY DEFAULT: with <see cref="Enabled"/> false (the default) the scheduler does NOTHING every cycle  -
/// it claims no tasks, calls no executors, and provisions/terminates NOTHING (it never can: it only rides
/// EXISTING boxes). With the defaults it is registered as a hosted service but every cycle is a no-op.
/// </summary>
public sealed class BackfillOptions
{
    public const string SectionName = "Backfill";

    /// <summary>Master switch. Default <c>false</c>  -  the scheduler stays fully inert until an operator turns it on.</summary>
    public bool Enabled { get; set; }

    /// <summary>How often the scheduler evaluates for idle paid capacity (seconds). Default 60; clamped to a 15s minimum.</summary>
    public int PollIntervalSeconds { get; set; } = 60;

    /// <summary>
    /// Safety margin (minutes) at the END of a box's paid window: the scheduler will NOT start new backfill
    /// work on a box whose remaining paid window (MinLifetime - age) is below this, so a job is not begun
    /// just before the box is eligible for teardown. Default 10.
    /// </summary>
    public int WindowMarginMinutes { get; set; } = 10;

    /// <summary>How many backfill tasks may run concurrently per cycle. Default 1 (backfill is strictly best-effort).</summary>
    public int MaxConcurrent { get; set; } = 1;

    /// <summary>
    /// When true, portal-side backfill (e.g. <see cref="BackfillKind"/>.BaseBundlePublish, which only touches
    /// the portal's own disk) may run whenever the feature is enabled and there is no paid demand, EVEN if no
    /// cloud box is currently idle. When false (the default), backfill runs ONLY while a paid box has idle
    /// headroom inside its window  -  the strict "ride paid idle time" interpretation.
    /// </summary>
    public bool AllowPortalSideWhenIdle { get; set; }

    /// <summary>
    /// Artifacts directory (matches <c>Artifacts:Directory</c>) the base-bundle producer writes under; a
    /// relative path is resolved against the content root. Default <c>App_Data/artifacts</c>.
    /// </summary>
    public string ArtifactsDirectory { get; set; } = "App_Data/artifacts";

    /// <summary>
    /// The base-bundle artifact NAME (matches <c>Hyperstack:BaseBundleName</c>); resolved to
    /// <c>{ArtifactsDirectory}/{BaseBundleName}.tar.gz</c>. Default <c>base-bundle/all</c>.
    /// </summary>
    public string BaseBundleName { get; set; } = "base-bundle/all";

    /// <summary>The poll interval as a clamped <see cref="TimeSpan"/> (15s floor).</summary>
    public TimeSpan PollInterval => TimeSpan.FromSeconds(Math.Max(15, PollIntervalSeconds));

    /// <summary>The end-of-window safety margin as a <see cref="TimeSpan"/> (never negative).</summary>
    public TimeSpan WindowMargin => TimeSpan.FromMinutes(Math.Max(0, WindowMarginMinutes));
}
