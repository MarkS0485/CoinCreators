using Foundry.Core.Data;
using Foundry.Core.Models;
using Foundry.Core.Models.Build;
using Foundry.Core.Services.Notifications;
using Foundry.Core.Services.Slack;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Services.Build.Cloud;

/// <summary>
/// The P11 DAY-AHEAD capacity planner, run as a hosted <see cref="BackgroundService"/>. Each cycle it builds
/// a forward-looking view of the next <see cref="PlannerOptions.LookAhead"/> of expected work  -  scheduled
/// coin updates the <c>CoinUpdateScheduler</c> will run (read straight off <c>Order.NextUpdateDueUtc</c>, the
/// same schedule state that scheduler owns  -  reused, not duplicated), recurring base-tree maintenance, and
/// the current queued build backlog  -  then does three things:
/// <list type="number">
/// <item>FORECAST: counts + per-hour demand buckets, exposed via <see cref="CurrentPlan"/> for an admin view.</item>
/// <item>PULL-FORWARD: scheduled update/maintenance occurrences whose <c>DueUtc</c> is within
/// <c>[now, now+LookAhead]</c> (i.e. due within a day) are enqueued EARLY as opportunistic Backfill tasks so
/// they ride idle/spot capacity ahead of time  -  up to <see cref="PlannerOptions.MaxPullForwardPerCycle"/> per
/// cycle, each tagged with its original DueUtc and an <c>EarliestStartUtc = DueUtc - LookAhead</c> so NOTHING
/// runs more than 24h early (enforced on enqueue AND again in the <c>BackfillQueue</c> claim). Idempotent via
/// a stable occurrence key. The planner NEVER provisions a box: pulled-forward work is best-effort + preempted
/// by paid demand on the backfill path.</item>
/// <item>CAPACITY ADVICE: a recommended fleet size for the peak demand bucket, logged + exposed. ADVISORY
/// ONLY  -  it does NOT override the reactive <see cref="FarmScaler"/> (that would destabilise it); it is a hook
/// the scaler could read later.</item>
/// </list>
///
/// INERT BY DEFAULT  -  with <see cref="PlannerOptions.Enabled"/> false (the default) every cycle is a no-op:
/// no forecast, no enqueue, no change. A jobless coin (no <c>DueUtc</c>) is NEVER a pull-forward candidate.
/// </summary>
public sealed class DayAheadPlanner(
    IServiceScopeFactory scopeFactory,
    IOptionsMonitor<PlannerOptions> plannerOptions,
    IOptionsMonitor<AutoScalingOptions> scalingOptions,
    IOptionsMonitor<HyperstackOptions> hyperstackOptions,
    TimeProvider clock,
    NotificationDispatcher notifications,
    ILogger<DayAheadPlanner> logger) : BackgroundService
{
    private volatile DayAheadPlan _currentPlan = DayAheadPlan.Empty;

    /// <summary>The most recent day-ahead forecast (for an admin view). <see cref="DayAheadPlan.Empty"/> until the first cycle / while disabled.</summary>
    public DayAheadPlan CurrentPlan => _currentPlan;

    /// <summary>The recurring maintenance the planner pulls forward, and the kind of backfill task it enqueues for it.</summary>
    private static readonly (string Target, BackfillKind Kind)[] MaintenanceJobs =
    [
        ("base-trees", BackfillKind.BaseTreeRefresh),
        ("base-bundle", BackfillKind.BaseBundlePublish),
    ];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var poll = plannerOptions.CurrentValue.PollInterval;
        using var timer = new PeriodicTimer(poll);

        logger.LogInformation(
            "DayAheadPlanner started: poll {Poll}m, lookAhead {Look}h (HARD MAX {Max}h), maxPullForward {Pull}/cycle. "
            + "INERT unless Planner:Enabled is true. NEVER provisions or terminates anything; pull-forward rides "
            + "opportunistic backfill (spot/idle, preempted by paid).",
            poll.TotalMinutes,
            plannerOptions.CurrentValue.LookAhead.TotalHours,
            PlannerOptions.MaxLookAheadHours,
            plannerOptions.CurrentValue.EffectiveMaxPullForwardPerCycle);

        do
        {
            try
            {
                await RunCycleAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "DayAheadPlanner cycle failed");
                notifications.OpsError(SlackChannelKind.Systems, "DayAheadPlanner cycle failed", ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>One scheduled occurrence that is a pull-forward candidate (a due time + a stable key + what to enqueue).</summary>
    private sealed record Candidate(string OccurrenceKey, DateTime DueUtc, BackfillKind Kind, string? Payload);

    /// <summary>
    /// One planner cycle. Guarded so the whole thing is a no-op while disabled; resolves a fresh DB scope;
    /// never throws (the caller's try/catch is a backstop). Builds the forecast, pulls forward due work, and
    /// publishes both the plan and the capacity advice.
    /// </summary>
    internal async Task RunCycleAsync(CancellationToken ct)
    {
        var opts = plannerOptions.CurrentValue;

        // INERT unless enabled. Nothing is forecast, enqueued, or changed otherwise.
        if (!opts.Enabled)
        {
            return;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var lookAhead = opts.LookAhead; // already clamped to <= 24h
        var horizon = now + lookAhead;

        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var queue = scope.ServiceProvider.GetRequiredService<IBackfillQueue>();

        // 1) FORECAST  -  gather the candidate occurrences due within [now, horizon], plus the current backlog.
        var candidates = await ForecastCandidatesAsync(db, now, horizon, ct);
        var queuedBuilds = await db.CoinRequests
            .CountAsync(r => r.Status == CoinRequestStatus.Queued && r.AssignedServerId == null, ct);

        // 2) PULL-FORWARD  -  enqueue due-within-a-day occurrences as early backfill, capped + idempotent.
        var pulled = await PullForwardAsync(queue, candidates, now, lookAhead, opts.EffectiveMaxPullForwardPerCycle, ct);

        // 3) Build the plan summary (counts + per-hour buckets + advisory peak fleet) and publish it.
        var plan = BuildPlan(now, lookAhead, candidates, queuedBuilds, pulled);
        _currentPlan = plan;

        logger.LogInformation(
            "DayAheadPlanner: window {Look}h -> {Updates} scheduled update(s), {Maint} maintenance occurrence(s), "
            + "{Backlog} queued build(s); peak demand {Peak} at {PeakHour:O}; ADVISORY fleet for peak: {Fleet} box(es). "
            + "Pulled forward {Pulled} occurrence(s) this cycle.",
            lookAhead.TotalHours, plan.ScheduledUpdates, plan.MaintenanceOccurrences, plan.QueuedBuilds,
            plan.PeakDemand, plan.PeakHourUtc, plan.RecommendedFleetForPeak, plan.PulledForwardThisCycle);
    }

    /// <summary>
    /// Build the day-ahead candidate set: scheduled coin updates (from <c>Order.NextUpdateDueUtc</c>, the
    /// CoinUpdateScheduler's own schedule state) due within the window, plus recurring maintenance whose next
    /// cadence slot lands within the window. Only occurrences with a real due time inside [now, horizon] are
    /// included  -  a job with no due time is never a candidate.
    /// </summary>
    private async Task<List<Candidate>> ForecastCandidatesAsync(
        AppDbContext db, DateTime now, DateTime horizon, CancellationToken ct)
    {
        var list = new List<Candidate>();

        // a) Scheduled coin updates  -  the SAME predicate the CoinUpdateScheduler claims on (Paid, plan
        //    schedules updates, has a coin request), but for the WHOLE window rather than only what is already
        //    due. We reuse its schedule state (NextUpdateDueUtc) rather than recomputing a cadence.
        var dueUpdates = await db.Orders
            .Where(o => o.Status == OrderStatus.Paid
                        && o.MaintenancePlan != MaintenancePlan.None
                        && o.CoinRequestId != null
                        && o.NextUpdateDueUtc != null
                        && o.NextUpdateDueUtc >= now
                        && o.NextUpdateDueUtc <= horizon)
            .Select(o => new { o.Id, o.OrderNumber, Due = o.NextUpdateDueUtc!.Value })
            .ToListAsync(ct);

        foreach (var o in dueUpdates)
        {
            // Stable per-occurrence key: jobtype:target:dueUtc. A re-run with the same due slot maps to the
            // same key, so the planner never double-enqueues one occurrence.
            var key = OccurrenceKey("update", o.OrderNumber, o.Due);
            var payload = $"{{\"orderId\":{o.Id},\"orderNumber\":\"{o.OrderNumber}\"}}";
            list.Add(new Candidate(key, o.Due, BackfillKind.SpeculativePrebuild, payload));
        }

        // b) Recurring maintenance  -  a daily cadence anchored to midnight UTC. The next slot at/after `now`
        //    is a candidate when it lands within the window. This is the cadence the BackfillScheduler's
        //    maintenance kinds (base-tree refresh / bundle) run on; pulling it forward warms idle capacity.
        foreach (var (target, kind) in MaintenanceJobs)
        {
            var nextSlot = NextDailySlot(now);
            if (nextSlot >= now && nextSlot <= horizon)
            {
                var key = OccurrenceKey("maint", target, nextSlot);
                list.Add(new Candidate(key, nextSlot, kind, Payload: null));
            }
        }

        return list;
    }

    /// <summary>
    /// Pull forward the due-within-a-day occurrences: for each candidate whose <c>DueUtc</c> is within
    /// <c>[now, now+lookAhead]</c> and not already enqueued (idempotent on the occurrence key), enqueue an
    /// early Backfill task tagged with the original due time and an <c>EarliestStartUtc = DueUtc - lookAhead</c>
    ///  -  the hard never-run-more-than-24h-early floor (lookAhead is already <= 24h). Capped per cycle. Returns
    /// the number of occurrences pulled forward this cycle.
    /// </summary>
    private async Task<int> PullForwardAsync(
        IBackfillQueue queue, List<Candidate> candidates, DateTime now, TimeSpan lookAhead, int cap, CancellationToken ct)
    {
        if (cap <= 0)
        {
            return 0;
        }

        var pulled = 0;
        // Soonest-due first so the most imminent work is pulled forward when the cap bites.
        foreach (var c in candidates.OrderBy(c => c.DueUtc))
        {
            if (pulled >= cap)
            {
                break;
            }

            // Eligibility: due within the look-ahead window. now >= DueUtc - lookAhead AND DueUtc <= horizon.
            // (ForecastCandidatesAsync already bounds DueUtc to [now, horizon], but re-check defensively.)
            if (c.DueUtc - now > lookAhead || c.DueUtc < now)
            {
                continue;
            }

            // Idempotency: skip if this occurrence is already Queued/Running/Completed.
            if (await queue.HasActiveOccurrenceAsync(c.OccurrenceKey, ct))
            {
                continue;
            }

            // The 24h-early floor. lookAhead <= 24h, so EarliestStartUtc >= DueUtc - 24h  -  never earlier.
            var earliestStart = c.DueUtc - lookAhead;
            await queue.EnqueueScheduledAsync(c.Kind, c.OccurrenceKey, c.DueUtc, earliestStart, c.Payload, ct: ct);
            pulled++;

            logger.LogInformation(
                "DayAheadPlanner: pulled forward occurrence '{Key}' (due {Due:O}) as a {Kind} backfill task; "
                + "earliestStart {Earliest:O} (<= 24h early).",
                c.OccurrenceKey, c.DueUtc, c.Kind, earliestStart);
        }

        return pulled;
    }

    /// <summary>
    /// Assemble the <see cref="DayAheadPlan"/>: hourly demand buckets across the window, the peak bucket, and
    /// the ADVISORY recommended fleet size for that peak (peak demand / smallest-tier slots-per-box, rounded
    /// up, clamped to MaxBoxes). Advisory only  -  it does not drive the scaler.
    /// </summary>
    private DayAheadPlan BuildPlan(
        DateTime now, TimeSpan lookAhead, List<Candidate> candidates, int queuedBuilds, int pulled)
    {
        var hours = Math.Max(1, (int)Math.Ceiling(lookAhead.TotalHours));
        var anchor = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0, DateTimeKind.Utc);

        var updates = new int[hours];
        var maint = new int[hours];
        foreach (var c in candidates)
        {
            var idx = (int)Math.Floor((c.DueUtc - anchor).TotalHours);
            if (idx < 0 || idx >= hours)
            {
                continue;
            }
            if (c.Kind == BackfillKind.SpeculativePrebuild)
            {
                updates[idx]++;
            }
            else
            {
                maint[idx]++;
            }
        }

        // The current queued backlog wants to run NOW  -  attribute it to the first bucket.
        var buckets = new List<PlanBucket>(hours);
        var peakDemand = 0;
        DateTime? peakHour = null;
        for (var i = 0; i < hours; i++)
        {
            var hourUtc = anchor.AddHours(i);
            var queuedThisHour = i == 0 ? queuedBuilds : 0;
            var bucket = new PlanBucket(hourUtc, updates[i], maint[i], queuedThisHour);
            buckets.Add(bucket);
            if (bucket.Demand > peakDemand)
            {
                peakDemand = bucket.Demand;
                peakHour = hourUtc;
            }
        }

        var recommendedFleet = RecommendFleetForPeak(peakDemand);

        return new DayAheadPlan(
            GeneratedUtc: now,
            LookAhead: lookAhead,
            ScheduledUpdates: updates.Sum(),
            MaintenanceOccurrences: maint.Sum(),
            QueuedBuilds: queuedBuilds,
            PulledForwardThisCycle: pulled,
            PeakDemand: peakDemand,
            PeakHourUtc: peakHour,
            RecommendedFleetForPeak: recommendedFleet,
            Buckets: buckets);
    }

    /// <summary>
    /// ADVISORY recommended box count for a peak demand: peak / slots-per-box (smallest tier's capacity),
    /// rounded up, clamped to <see cref="AutoScalingOptions.MaxBoxes"/>. Zero demand => zero boxes. This is a
    /// hint the reactive FarmScaler could read; it is NEVER applied here.
    /// </summary>
    private int RecommendFleetForPeak(int peakDemand)
    {
        if (peakDemand <= 0)
        {
            return 0;
        }

        var scaling = scalingOptions.CurrentValue;
        var slotsPerBox = SmallestTierCapacity(scaling);
        var boxes = (int)Math.Ceiling(peakDemand / (double)slotsPerBox);
        return Math.Clamp(boxes, 1, Math.Max(1, scaling.MaxBoxes));
    }

    /// <summary>Slots per box for the smallest tier (from the Hyperstack tier config), or 2 when unconfigured.</summary>
    private int SmallestTierCapacity(AutoScalingOptions scaling)
    {
        var tier = hyperstackOptions.CurrentValue.FindTier(scaling.SmallestTier);
        var cap = tier?.Capacity ?? 0;
        return cap > 0 ? cap : 2;
    }

    /// <summary>The next daily maintenance slot at/after <paramref name="now"/>  -  midnight UTC cadence.</summary>
    private static DateTime NextDailySlot(DateTime now)
    {
        var today = new DateTime(now.Year, now.Month, now.Day, 0, 0, 0, DateTimeKind.Utc);
        return today >= now ? today : today.AddDays(1);
    }

    /// <summary>A stable occurrence key: <c>jobtype:target:dueUtc(round-trip)</c>. Same occurrence => same key.</summary>
    private static string OccurrenceKey(string jobType, string target, DateTime dueUtc)
        => $"{jobType}:{target}:{dueUtc:O}";
}
