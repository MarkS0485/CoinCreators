using Foundry.Core.Models.Build;

namespace Foundry.Core.Services.Build.Cloud;

/// <summary>
/// The COGS (cost-of-goods-sold) ledger for the on-demand cloud build farm (P9). A build box is an operating
/// cost; this service captures EVERY box open/close and attributes the cost to orders.
///
/// COST IS COMPUTED, NEVER BILLED: there is no external billing API. A box's cost is
/// <c>HourlyRate x hours(Started -> Ended)</c>, the hourly rate being the price-book figure captured at open
/// time. The lifecycle is hooked at the central choke points  -  <c>OpenAsync</c> from
/// <c>RemoteServerService.UpsertCloudBoxAsync</c> (box provisioned) and <c>CloseAsync</c> from
/// <c>MarkCloudBoxTerminatedAsync</c> (box gone)  -  so the scaler, reaper, provisioner and the admin terminate
/// action are ALL captured. Both are idempotent so the same box is never double-counted.
/// </summary>
public interface ICostLedger
{
    /// <summary>
    /// Open a ledger line for a freshly provisioned box. IDEMPOTENT on <paramref name="cloudBoxId"/>: a second
    /// open for a box that already has an OPEN line is a no-op (it does not double-open). Best-effort caller
    /// contract: a ledger failure must never break provisioning.
    /// </summary>
    Task OpenAsync(
        string cloudBoxId, string? agentId, string? tier, string? flavorName, string? region,
        BuildJobClass jobClass, decimal hourlyRate, bool isCpuOnly, DateTime startedUtc, CancellationToken ct = default);

    /// <summary>
    /// Close the open ledger line for <paramref name="cloudBoxId"/>: set <see cref="BoxCostEntry.EndedUtc"/> and
    /// compute <see cref="BoxCostEntry.ComputedCost"/> = rate x hours. IDEMPOTENT: closing an already-closed or
    /// unknown box is a no-op (logged at debug). Returns the computed cost, or null when there was nothing to close.
    /// </summary>
    Task<decimal?> CloseAsync(string cloudBoxId, DateTime endedUtc, CancellationToken ct = default);

    /// <summary>
    /// Roll up the cost over <paramref name="fromUtc"/>..<paramref name="toUtc"/> (inclusive of any line whose
    /// window overlaps the range). Closed lines contribute their <see cref="BoxCostEntry.ComputedCost"/>; still-open
    /// lines accrue to "now". Returns totals by day, by job class, by tier+region, and the grand total.
    /// </summary>
    Task<CostSummary> SummariseAsync(DateTime fromUtc, DateTime toUtc, CancellationToken ct = default);

    /// <summary>
    /// Attribute build-box cost to one order's coin request. APPORTIONMENT: each box's cost is divided across
    /// the builds that ran on it by build DURATION  -  a build's share = <c>box.cost x buildDuration / (durations
    /// of all builds on that box)</c>. The order's COGS is the sum of its builds' shares across every box they
    /// touched. (A box that served only this order's single build attributes its whole cost to the order.)
    /// </summary>
    Task<OrderCogs> CostForOrderAsync(int coinRequestId, CancellationToken ct = default);
}

/// <summary>One day's total COGS ($)  -  the by-day breakdown in a <see cref="CostSummary"/>.</summary>
/// <param name="Day">The UTC calendar day.</param>
/// <param name="Cost">Total $ accrued for boxes on that day.</param>
public sealed record DailyCost(DateOnly Day, decimal Cost);

/// <summary>Total COGS ($) and box count for one job class.</summary>
/// <param name="JobClass">The job class.</param>
/// <param name="Cost">Total $ across boxes of that class.</param>
/// <param name="BoxCount">How many ledger lines fell in that class.</param>
public sealed record JobClassCost(BuildJobClass JobClass, decimal Cost, int BoxCount);

/// <summary>Total COGS ($) and box count for one tier+region pair.</summary>
/// <param name="Tier">The capacity tier (or "unknown").</param>
/// <param name="Region">The region (or "unknown").</param>
/// <param name="Cost">Total $ for that tier+region.</param>
/// <param name="BoxCount">How many ledger lines fell in that tier+region.</param>
public sealed record TierRegionCost(string Tier, string Region, decimal Cost, int BoxCount);

/// <summary>
/// A COGS rollup over a time window: the grand total plus the by-day / by-job-class / by-tier-region
/// breakdowns. Still-open boxes are accrued to the rollup's "now". Money is <c>decimal</c>.
/// </summary>
/// <param name="FromUtc">The window start.</param>
/// <param name="ToUtc">The window end.</param>
/// <param name="GrandTotal">Total $ across every line overlapping the window.</param>
/// <param name="OpenBoxCount">How many of the contributing lines are still open (accrued to now).</param>
/// <param name="ByDay">Per-day totals, ascending.</param>
/// <param name="ByJobClass">Per-job-class totals.</param>
/// <param name="ByTierRegion">Per-tier+region totals.</param>
public sealed record CostSummary(
    DateTime FromUtc,
    DateTime ToUtc,
    decimal GrandTotal,
    int OpenBoxCount,
    IReadOnlyList<DailyCost> ByDay,
    IReadOnlyList<JobClassCost> ByJobClass,
    IReadOnlyList<TierRegionCost> ByTierRegion);

/// <summary>One build's share of a box's cost, for the per-order COGS breakdown.</summary>
/// <param name="BuildRunId">The <see cref="BuildRun"/> id.</param>
/// <param name="CloudBoxId">The box the build ran on (or null when it could not be resolved).</param>
/// <param name="DurationSeconds">The build's duration in seconds (the apportionment weight).</param>
/// <param name="Cost">The build's attributed $ share of its box's cost.</param>
public sealed record BuildCostShare(int BuildRunId, string? CloudBoxId, double DurationSeconds, decimal Cost);

/// <summary>
/// The cost of goods sold for one order's coin request: the total attributed build-box $ plus the per-build
/// breakdown that produced it (each build's duration-weighted share of its box).
/// </summary>
/// <param name="CoinRequestId">The coin request the COGS is for.</param>
/// <param name="TotalCost">The summed attributed cost ($).</param>
/// <param name="Builds">The per-build shares that make up the total.</param>
public sealed record OrderCogs(int CoinRequestId, decimal TotalCost, IReadOnlyList<BuildCostShare> Builds);
