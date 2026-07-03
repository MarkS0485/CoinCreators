using Foundry.Core.Data;
using Foundry.Core.Models.Build;
using Microsoft.EntityFrameworkCore;

namespace Foundry.Core.Services.Build.Cloud;

/// <summary>
/// Default <see cref="ICostLedger"/> over <see cref="AppDbContext"/> (SCOPED  -  it uses the DbContext). Computes
/// every box's cost itself (rate x hours); never calls a billing API. Idempotent open/close so a box is never
/// double-counted, and the open/close maths rounds to 4 dp so the money stays exact under <c>decimal</c>.
/// </summary>
public sealed class CostLedger(AppDbContext db, TimeProvider clock, ILogger<CostLedger> logger) : ICostLedger
{
    /// <summary>Rounding for computed/accrued money  -  4 dp, away-from-zero (sub-cent precision for sub-$ rates).</summary>
    private const int MoneyDecimals = 4;

    public async Task OpenAsync(
        string cloudBoxId, string? agentId, string? tier, string? flavorName, string? region,
        BuildJobClass jobClass, decimal hourlyRate, bool isCpuOnly, DateTime startedUtc, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(cloudBoxId))
        {
            return;
        }
        cloudBoxId = cloudBoxId.Trim();

        // Idempotent: never double-open. If an OPEN line already exists for this box id, leave it untouched.
        var existingOpen = await db.BoxCostEntries
            .AnyAsync(e => e.CloudBoxId == cloudBoxId && e.EndedUtc == null, ct);
        if (existingOpen)
        {
            logger.LogDebug("CostLedger: open for box {BoxId} skipped  -  an open line already exists.", cloudBoxId);
            return;
        }

        db.BoxCostEntries.Add(new BoxCostEntry
        {
            CloudBoxId = cloudBoxId,
            AgentId = string.IsNullOrWhiteSpace(agentId) ? null : agentId.Trim(),
            Tier = string.IsNullOrWhiteSpace(tier) ? null : tier.Trim(),
            FlavorName = string.IsNullOrWhiteSpace(flavorName) ? null : flavorName.Trim(),
            Region = string.IsNullOrWhiteSpace(region) ? null : region.Trim(),
            JobClass = jobClass,
            HourlyRate = hourlyRate,
            IsCpuOnly = isCpuOnly,
            StartedUtc = DateTime.SpecifyKind(startedUtc, DateTimeKind.Utc),
            EndedUtc = null,
            ComputedCost = null,
        });
        await db.SaveChangesAsync(ct);
        logger.LogInformation(
            "CostLedger: opened box {BoxId} ({Tier}/{Flavor}, {JobClass}) at ${Rate}/hr.",
            cloudBoxId, tier, flavorName, jobClass, hourlyRate);
    }

    public async Task<decimal?> CloseAsync(string cloudBoxId, DateTime endedUtc, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(cloudBoxId))
        {
            return null;
        }
        cloudBoxId = cloudBoxId.Trim();
        var ended = DateTime.SpecifyKind(endedUtc, DateTimeKind.Utc);

        // The newest OPEN line for this box id (idempotent: an already-closed/unknown box has none -> no-op).
        var entry = await db.BoxCostEntries
            .Where(e => e.CloudBoxId == cloudBoxId && e.EndedUtc == null)
            .OrderByDescending(e => e.StartedUtc)
            .FirstOrDefaultAsync(ct);
        if (entry is null)
        {
            logger.LogDebug("CostLedger: close for box {BoxId} is a no-op (no open line).", cloudBoxId);
            return null;
        }

        // Never let a clock skew produce a negative duration.
        if (ended < entry.StartedUtc)
        {
            ended = entry.StartedUtc;
        }

        var cost = ComputeCost(entry.HourlyRate, entry.StartedUtc, ended);
        entry.EndedUtc = ended;
        entry.ComputedCost = cost;
        await db.SaveChangesAsync(ct);

        logger.LogInformation(
            "CostLedger: closed box {BoxId} after {Hours:0.###}h at ${Rate}/hr = ${Cost}.",
            cloudBoxId, (ended - entry.StartedUtc).TotalHours, entry.HourlyRate, cost);
        return cost;
    }

    public async Task<CostSummary> SummariseAsync(DateTime fromUtc, DateTime toUtc, CancellationToken ct = default)
    {
        var from = DateTime.SpecifyKind(fromUtc, DateTimeKind.Utc);
        var to = DateTime.SpecifyKind(toUtc, DateTimeKind.Utc);
        if (to < from)
        {
            (from, to) = (to, from);
        }
        var now = clock.GetUtcNow().UtcDateTime;

        // Pull every line whose window OVERLAPS [from, to]: started on/before `to`, and not ended before `from`.
        // (Open lines have no end; their accrual end is min(now, to).)
        var entries = await db.BoxCostEntries
            .AsNoTracking()
            .Where(e => e.StartedUtc <= to && (e.EndedUtc == null || e.EndedUtc >= from))
            .ToListAsync(ct);

        decimal grandTotal = 0m;
        var openCount = 0;
        var byDay = new Dictionary<DateOnly, decimal>();
        var byJobClass = new Dictionary<BuildJobClass, (decimal Cost, int Count)>();
        var byTierRegion = new Dictionary<(string Tier, string Region), (decimal Cost, int Count)>();

        foreach (var e in entries)
        {
            // The cost attributable to this entry WITHIN the window: clamp its [start, end] to [from, to],
            // an open line ending at `now` (capped at `to`).
            var entryEnd = e.EndedUtc ?? now;
            if (e.EndedUtc is null)
            {
                openCount++;
            }
            var windowStart = e.StartedUtc > from ? e.StartedUtc : from;
            var windowEnd = entryEnd < to ? entryEnd : to;
            if (windowEnd < windowStart)
            {
                continue;
            }

            var cost = ComputeCost(e.HourlyRate, windowStart, windowEnd);
            grandTotal += cost;

            // By job class + by tier/region (whole-entry counts).
            var jc = byJobClass.GetValueOrDefault(e.JobClass);
            byJobClass[e.JobClass] = (jc.Cost + cost, jc.Count + 1);

            var key = (e.Tier ?? "unknown", e.Region ?? "unknown");
            var tr = byTierRegion.GetValueOrDefault(key);
            byTierRegion[key] = (tr.Cost + cost, tr.Count + 1);

            // By day: split the clamped window across the UTC calendar days it spans, pro-rata by time-in-day.
            SplitAcrossDays(byDay, e.HourlyRate, windowStart, windowEnd);
        }

        return new CostSummary(
            from,
            to,
            Round(grandTotal),
            openCount,
            byDay.OrderBy(kv => kv.Key).Select(kv => new DailyCost(kv.Key, Round(kv.Value))).ToList(),
            byJobClass.Select(kv => new JobClassCost(kv.Key, Round(kv.Value.Cost), kv.Value.Count)).ToList(),
            byTierRegion
                .OrderBy(kv => kv.Key.Tier).ThenBy(kv => kv.Key.Region)
                .Select(kv => new TierRegionCost(kv.Key.Tier, kv.Key.Region, Round(kv.Value.Cost), kv.Value.Count))
                .ToList());
    }

    public async Task<OrderCogs> CostForOrderAsync(int coinRequestId, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;

        // 1. The order's builds (one BuildRun per attempt) with a known server + start time.
        var runs = await db.BuildRuns
            .AsNoTracking()
            .Where(r => r.CoinRequestId == coinRequestId && r.AssignedServerId != null)
            .ToListAsync(ct);

        if (runs.Count == 0)
        {
            return new OrderCogs(coinRequestId, 0m, []);
        }

        // 2. Map each build's server -> its cloud box id (only Remote rows with a CloudBoxId are billable boxes).
        var serverIds = runs.Select(r => r.AssignedServerId!.Value).Distinct().ToList();
        var serverBoxId = await db.RemoteServers
            .AsNoTracking()
            .Where(s => serverIds.Contains(s.Id) && s.CloudBoxId != null)
            .ToDictionaryAsync(s => s.Id, s => s.CloudBoxId!, ct);

        // 3. The cost of every box those builds ran on (open lines accrue to now).
        var boxIds = serverBoxId.Values.Distinct().ToList();
        var boxEntries = await db.BoxCostEntries
            .AsNoTracking()
            .Where(e => boxIds.Contains(e.CloudBoxId))
            .ToListAsync(ct);
        var boxCost = boxEntries
            .GroupBy(e => e.CloudBoxId, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => g.Sum(e => e.ComputedCost ?? ComputeCost(e.HourlyRate, e.StartedUtc, now)),
                StringComparer.Ordinal);

        // 4. For each box, gather the durations of ALL builds (across all orders) that ran on it  -  the
        //    apportionment denominator: a build's share = box.cost x buildDuration / (durations on that box).
        var boxBuildDurations = await BuildDurationsByBoxAsync(boxIds, serverBoxId, now, ct);

        // 5. Attribute: this order's builds get their duration-weighted slice of each box's cost.
        var shares = new List<BuildCostShare>();
        decimal total = 0m;
        foreach (var run in runs)
        {
            var boxId = serverBoxId.GetValueOrDefault(run.AssignedServerId!.Value);
            var duration = DurationSeconds(run, now);
            if (boxId is null || !boxCost.TryGetValue(boxId, out var cost))
            {
                // Build did not run on a billable cloud box (e.g. the Internal in-app library) -> no COGS.
                shares.Add(new BuildCostShare(run.Id, boxId, duration, 0m));
                continue;
            }

            var totalOnBox = boxBuildDurations.GetValueOrDefault(boxId, 0d);
            // No measurable duration anywhere on the box (instantaneous builds) -> attribute the whole box cost
            // (the order's build was the only thing that ran on it). Otherwise duration-weighted slice.
            var share = totalOnBox <= 0d
                ? Round(cost)
                : Round(cost * (decimal)(duration / totalOnBox));

            shares.Add(new BuildCostShare(run.Id, boxId, duration, share));
            total += share;
        }

        return new OrderCogs(coinRequestId, Round(total), shares);
    }

    /// <summary>
    /// Sum of build DURATIONS (seconds) per box across EVERY order: for each billable box id, total the
    /// duration of all BuildRuns whose assigned server maps to that box. This is the apportionment denominator.
    /// </summary>
    private async Task<Dictionary<string, double>> BuildDurationsByBoxAsync(
        IReadOnlyList<string> boxIds, IReadOnlyDictionary<int, string> serverBoxId, DateTime now, CancellationToken ct)
    {
        if (boxIds.Count == 0)
        {
            return [];
        }

        // All server ids that map to any of these boxes (a box's RemoteServer rows by CloudBoxId).
        var boxServerIds = await db.RemoteServers
            .AsNoTracking()
            .Where(s => s.CloudBoxId != null && boxIds.Contains(s.CloudBoxId))
            .Select(s => new { s.Id, s.CloudBoxId })
            .ToListAsync(ct);
        var serverToBox = boxServerIds.ToDictionary(x => x.Id, x => x.CloudBoxId!);

        var allServerIds = serverToBox.Keys.ToList();
        var runs = await db.BuildRuns
            .AsNoTracking()
            .Where(r => r.AssignedServerId != null && allServerIds.Contains(r.AssignedServerId!.Value))
            .Select(r => new { r.AssignedServerId, r.StartedUtc, r.FinishedUtc })
            .ToListAsync(ct);

        var totals = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var r in runs)
        {
            if (!serverToBox.TryGetValue(r.AssignedServerId!.Value, out var boxId))
            {
                continue;
            }
            var dur = DurationSeconds(r.StartedUtc, r.FinishedUtc, now);
            totals[boxId] = totals.GetValueOrDefault(boxId, 0d) + dur;
        }
        return totals;
    }

    /// <summary>A build's duration in seconds (a running build accrues to <paramref name="now"/>; never negative).</summary>
    private static double DurationSeconds(BuildRun run, DateTime now) => DurationSeconds(run.StartedUtc, run.FinishedUtc, now);

    private static double DurationSeconds(DateTime startedUtc, DateTime? finishedUtc, DateTime now)
    {
        var end = finishedUtc ?? now;
        var seconds = (end - startedUtc).TotalSeconds;
        return seconds < 0d ? 0d : seconds;
    }

    /// <summary>Cost ($) = rate x hours(start -> end), rounded to <see cref="MoneyDecimals"/> dp (never negative).</summary>
    private static decimal ComputeCost(decimal hourlyRate, DateTime startUtc, DateTime endUtc)
    {
        var hours = (decimal)(endUtc - startUtc).TotalHours;
        if (hours < 0m)
        {
            hours = 0m;
        }
        return Round(hourlyRate * hours);
    }

    /// <summary>Accrue a [start, end] segment's cost into the per-day map, pro-rata across the UTC days it spans.</summary>
    private static void SplitAcrossDays(Dictionary<DateOnly, decimal> byDay, decimal hourlyRate, DateTime start, DateTime end)
    {
        var cursor = start;
        while (cursor < end)
        {
            var dayEnd = DateTime.SpecifyKind(cursor.Date.AddDays(1), DateTimeKind.Utc);
            var segmentEnd = dayEnd < end ? dayEnd : end;
            var day = DateOnly.FromDateTime(cursor);
            byDay[day] = byDay.GetValueOrDefault(day) + ComputeCost(hourlyRate, cursor, segmentEnd);
            cursor = segmentEnd;
        }
    }

    private static decimal Round(decimal value) => Math.Round(value, MoneyDecimals, MidpointRounding.AwayFromZero);
}
