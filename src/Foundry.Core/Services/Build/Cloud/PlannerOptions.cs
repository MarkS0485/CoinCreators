namespace Foundry.Core.Services.Build.Cloud;

/// <summary>
/// Bound from the <c>Planner</c> config section. Configures the <see cref="DayAheadPlanner"/>  -  the P11
/// day-ahead capacity planner that forecasts the next day's expected build/update volume, PULLS scheduled
/// update/maintenance jobs FORWARD onto idle/spot capacity (never more than 24h early), and emits advisory
/// peak-capacity sizing the reactive <c>FarmScaler</c> could later read.
///
/// INERT BY DEFAULT: with <see cref="Enabled"/> false (the default) the planner does NOTHING every cycle  -
/// it forecasts nothing, enqueues nothing, and changes no behaviour. The hosted service is registered but a
/// cycle returns immediately, so the app behaves exactly as today. The planner NEVER provisions or
/// terminates a box: pulled-forward work rides the opportunistic <c>BackfillScheduler</c> path (spot/idle
/// capacity, preempted by paid demand)  -  it is best-effort and interruption-tolerant by definition.
/// </summary>
public sealed class PlannerOptions
{
    public const string SectionName = "Planner";

    /// <summary>The HARD maximum look-ahead (hours). A scheduled job is NEVER pulled forward more than this
    /// far early  -  the never-run-more-than-24h-early rule is anchored here. <see cref="LookAhead"/> is clamped
    /// to this ceiling regardless of configured <see cref="LookAheadHours"/>.</summary>
    public const int MaxLookAheadHours = 24;

    /// <summary>Master switch. Default <c>false</c>  -  the planner stays fully inert until an operator turns it on.</summary>
    public bool Enabled { get; set; }

    /// <summary>How often (minutes) the planner re-forecasts and pulls work forward. Default 30; clamped to a 5-minute minimum.</summary>
    public int PollIntervalMinutes { get; set; } = 30;

    /// <summary>
    /// How far ahead (hours) the planner looks. A scheduled job is eligible to pull forward ONLY when
    /// <c>now >= DueUtc - LookAhead</c> and NEVER when its <c>DueUtc</c> is more than this far away. HARD-CLAMPED
    /// to <see cref="MaxLookAheadHours"/> (24) so nothing ever runs more than a day early. Default 24.
    /// </summary>
    public int LookAheadHours { get; set; } = MaxLookAheadHours;

    /// <summary>The maximum number of scheduled occurrences pulled forward per cycle (rate limit). Default 5; min 0.</summary>
    public int MaxPullForwardPerCycle { get; set; } = 5;

    /// <summary>
    /// When true (the default) pulled-forward work is intended for SPOT/interruption-tolerant capacity. The
    /// pull-forward path always rides opportunistic backfill (preempted by paid), so this is informational
    /// for the capacity advice; pulled-forward work is best-effort and interruption-tolerant regardless.
    /// </summary>
    public bool UseSpotForPulledForward { get; set; } = true;

    /// <summary>The poll interval as a clamped <see cref="TimeSpan"/> (5-minute floor).</summary>
    public TimeSpan PollInterval => TimeSpan.FromMinutes(Math.Max(5, PollIntervalMinutes));

    /// <summary>The effective look-ahead as a <see cref="TimeSpan"/>, clamped to [0, <see cref="MaxLookAheadHours"/>] hours.</summary>
    public TimeSpan LookAhead => TimeSpan.FromHours(Math.Clamp(LookAheadHours, 0, MaxLookAheadHours));

    /// <summary>The per-cycle pull-forward cap, never negative.</summary>
    public int EffectiveMaxPullForwardPerCycle => Math.Max(0, MaxPullForwardPerCycle);
}
