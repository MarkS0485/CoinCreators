namespace Foundry.Core.Services.Build.Cloud;

/// <summary>
/// Bound from the <c>Maintenance</c> config section. Configures the <see cref="MaintenanceFallback"/> guard  -
/// the P5 backstop that ensures overdue base maintenance (base-tree refresh + base-bundle publish) still
/// happens on a BUSY farm where the opportunistic <see cref="BackfillScheduler"/> never gets idle/spot
/// capacity to run it.
///
/// Most maintenance runs for FREE via the day-ahead planner (P11) -> backfill (P3b) on idle/spot capacity. P5
/// only covers the gap: it (1) re-enqueues the maintenance occurrence if the base bundle is overdue (idle
/// farms then run it for free), and (2) as a LAST RESORT on a busy farm, provisions ONE cheap spot box so the
/// backfill executors have somewhere to run  -  the <see cref="FleetReaper"/> tears it down once idle past the floor.
///
/// INERT BY DEFAULT: with <see cref="Enabled"/> false (the default) every cycle is a no-op. The escalation
/// (busy-farm provisioning) is gated ADDITIONALLY behind <c>Hyperstack:Enabled</c> AND a non-zero
/// <see cref="ProvisionWhenBusyMinutes"/>, so the guard never provisions unless explicitly opted in.
/// </summary>
public sealed class MaintenanceOptions
{
    public const string SectionName = "Maintenance";

    /// <summary>Master switch. Default <c>false</c>  -  the guard stays fully inert until an operator turns it on.</summary>
    public bool Enabled { get; set; }

    /// <summary>How often (minutes) the guard checks maintenance freshness. Default 60; clamped to a 15-minute minimum.</summary>
    public int CheckIntervalMinutes { get; set; } = 60;

    /// <summary>
    /// Maintenance is OVERDUE when the base bundle artifact is missing OR older than this many hours. Default 36.
    /// </summary>
    public int StalenessThresholdHours { get; set; } = 36;

    /// <summary>
    /// BUSY-FARM ESCALATION threshold (minutes). Default <c>0</c> => escalation DISABLED (the guard only ever
    /// re-enqueues the maintenance task; it never provisions a box). When &gt; 0 the guard provisions ONE cheap
    /// spot box only after a maintenance task has stayed Queued-but-never-Running (starved of idle/spot capacity)
    /// for at least this long  -  i.e. the farm has been continuously busy enough that backfill never ran it.
    /// </summary>
    public int ProvisionWhenBusyMinutes { get; set; }

    /// <summary>The hard ceiling on the number of fallback boxes the guard will have outstanding at once. Default 1.</summary>
    public int MaxFallbackBoxes { get; set; } = 1;

    /// <summary>The check interval as a clamped <see cref="TimeSpan"/> (15-minute floor).</summary>
    public TimeSpan CheckInterval => TimeSpan.FromMinutes(Math.Max(15, CheckIntervalMinutes));

    /// <summary>The staleness threshold as a <see cref="TimeSpan"/> (never negative).</summary>
    public TimeSpan StalenessThreshold => TimeSpan.FromHours(Math.Max(0, StalenessThresholdHours));

    /// <summary>The busy-farm escalation delay as a <see cref="TimeSpan"/> (never negative).</summary>
    public TimeSpan ProvisionWhenBusy => TimeSpan.FromMinutes(Math.Max(0, ProvisionWhenBusyMinutes));

    /// <summary>True when busy-farm escalation is enabled (a positive <see cref="ProvisionWhenBusyMinutes"/>).</summary>
    public bool EscalationEnabled => ProvisionWhenBusyMinutes > 0;

    /// <summary>The maximum outstanding fallback boxes, never negative.</summary>
    public int EffectiveMaxFallbackBoxes => Math.Max(0, MaxFallbackBoxes);
}
