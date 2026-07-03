namespace Foundry.Core.Services.Build.Cloud;

/// <summary>
/// The forecast bucket for one hour of the day-ahead window: how many scheduled updates and maintenance
/// occurrences fall due in that hour, plus the queued build backlog attributed to it. <see cref="Demand"/>
/// is the summed expected concurrent work in the bucket.
/// </summary>
public sealed record PlanBucket(DateTime HourUtc, int ScheduledUpdates, int Maintenance, int QueuedBuilds)
{
    /// <summary>The total expected work that wants to run in this hour (updates + maintenance + backlog).</summary>
    public int Demand => ScheduledUpdates + Maintenance + QueuedBuilds;
}

/// <summary>
/// An immutable day-ahead capacity FORECAST produced by the <see cref="DayAheadPlanner"/> each cycle. It
/// summarises the expected build/update volume across the look-ahead window (counts + per-hour demand
/// buckets), the peak concurrent demand and the hour it falls in, the count of jobs PULLED FORWARD this
/// cycle, and the ADVISORY recommended fleet size for the peak bucket. It is a read-only snapshot for an
/// admin view + logging  -  it changes NO behaviour on its own (the advice is advisory; the FarmScaler stays
/// reactive). <see cref="Empty"/> is the inert/default value (planner disabled or nothing forecast).
/// </summary>
public sealed record DayAheadPlan(
    DateTime GeneratedUtc,
    TimeSpan LookAhead,
    int ScheduledUpdates,
    int MaintenanceOccurrences,
    int QueuedBuilds,
    int PulledForwardThisCycle,
    int PeakDemand,
    DateTime? PeakHourUtc,
    int RecommendedFleetForPeak,
    IReadOnlyList<PlanBucket> Buckets)
{
    /// <summary>The inert default  -  what the getter returns before the first cycle / while the planner is disabled.</summary>
    public static DayAheadPlan Empty { get; } = new(
        GeneratedUtc: DateTime.MinValue,
        LookAhead: TimeSpan.Zero,
        ScheduledUpdates: 0,
        MaintenanceOccurrences: 0,
        QueuedBuilds: 0,
        PulledForwardThisCycle: 0,
        PeakDemand: 0,
        PeakHourUtc: null,
        RecommendedFleetForPeak: 0,
        Buckets: []);

    /// <summary>Total scheduled work in the window (updates + maintenance)  -  the pull-forward candidate pool size.</summary>
    public int ScheduledTotal => ScheduledUpdates + MaintenanceOccurrences;
}
