using Foundry.Core.Data;
using Foundry.Core.Models;
using Foundry.Core.Models.Build;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Services.Build.Cloud;

/// <summary>
/// The P5 MAINTENANCE-FALLBACK guard, run as a hosted <see cref="BackgroundService"/>. Most base maintenance
/// (base-tree refresh + base-bundle publish) runs for FREE via the day-ahead planner (P11) pulling it forward
/// onto idle/spot capacity, where the opportunistic <see cref="BackfillScheduler"/> (P3b) runs it. P5 covers
/// the GAP: on a BUSY farm where backfill never gets idle/spot capacity, an overdue base bundle would never be
/// rebuilt. This guard ensures it still happens.
///
/// Each cycle (only when <see cref="MaintenanceOptions.Enabled"/>):
/// <list type="number">
/// <item>FRESHNESS  -  look at the base-bundle artifact (<c>{ArtifactsDir}/{BaseBundleName}.tar.gz</c>)
/// last-write time. Missing or older than <see cref="MaintenanceOptions.StalenessThresholdHours"/> => maintenance
/// is OVERDUE (also exposed via <see cref="IsMaintenanceOverdue"/> for an admin view).</item>
/// <item>ENQUEUE  -  when overdue, ensure a maintenance Backfill task exists (a <c>BaseBundlePublish</c> + a
/// <c>BaseTreeRefresh</c>), idempotently via a stable per-day <c>OccurrenceKey</c> (reusing the planner's key
/// idea). On an idle farm this alone is enough: backfill will run it for free.</item>
/// <item>BUSY-FARM ESCALATION (only when <c>Hyperstack:Enabled</c> AND
/// <see cref="MaintenanceOptions.ProvisionWhenBusyMinutes"/> &gt; 0): if a maintenance task has stayed
/// Queued-but-never-Running for >= that long (no idle/spot box ever picked it up), AND we are below
/// <c>AutoScaling:MaxBoxes</c>, AND fewer than <see cref="MaintenanceOptions.MaxFallbackBoxes"/> fallback boxes
/// already exist, provision ONE cheap box via <see cref="IBuildBoxProvisioner.ProvisionForTierAsync"/> with
/// tier <c>cpu</c> + <see cref="BuildJobClass.Testing"/> (so SPOT is allowed and the <=$0.50 cap applies). The
/// backfill executors then run on it; the <see cref="FleetReaper"/> tears it down once idle past the floor.</item>
/// </list>
///
/// It NEVER builds its own provisioning/termination: it only DECIDES to enqueue (always) and escalate (last
/// resort), reusing the <see cref="IBuildBoxProvisioner"/> + the reaper. It never interferes with paid capacity
///  -  escalation fires only when maintenance has been STARVED, never to serve paid demand. INERT BY DEFAULT.
/// </summary>
public sealed class MaintenanceFallback(
    IServiceScopeFactory scopeFactory,
    IBuildBoxProvisioner provisioner,
    IOptionsMonitor<MaintenanceOptions> maintenanceOptions,
    IOptionsMonitor<BackfillOptions> backfillOptions,
    IOptionsMonitor<AutoScalingOptions> scalingOptions,
    IOptionsMonitor<HyperstackOptions> hyperstackOptions,
    IWebHostEnvironment env,
    TimeProvider clock,
    Foundry.Core.Services.Notifications.NotificationDispatcher notifications,
    ILogger<MaintenanceFallback> logger) : BackgroundService
{
    /// <summary>The tier the fallback box is provisioned at  -  CPU-only + Testing job class => spot allowed, <=$0.50 cap.</summary>
    private const string FallbackTier = "cpu";

    /// <summary>The recurring maintenance the guard re-enqueues when overdue, and the backfill kind for each.</summary>
    private static readonly (string Target, BackfillKind Kind)[] MaintenanceJobs =
    [
        ("base-bundle", BackfillKind.BaseBundlePublish),
        ("base-trees", BackfillKind.BaseTreeRefresh),
    ];

    private volatile bool _overdue;

    /// <summary>
    /// True when base maintenance is currently OVERDUE (the base bundle is missing or stale beyond the
    /// threshold), as of the last cycle. False until the first cycle runs / while disabled. For an admin view.
    /// </summary>
    public bool IsMaintenanceOverdue => _overdue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var poll = maintenanceOptions.CurrentValue.CheckInterval;
        using var timer = new PeriodicTimer(poll);

        logger.LogInformation(
            "MaintenanceFallback started: check every {Poll}m, staleness {Stale}h, escalate-when-busy {Busy}m "
            + "(0 => never provision), maxFallbackBoxes {Max}. INERT unless Maintenance:Enabled is true; escalation "
            + "ALSO gated by Hyperstack:Enabled. Reuses the BuildBoxProvisioner + the reaper  -  never provisions/"
            + "terminates on its own.",
            poll.TotalMinutes,
            maintenanceOptions.CurrentValue.StalenessThresholdHours,
            maintenanceOptions.CurrentValue.ProvisionWhenBusyMinutes,
            maintenanceOptions.CurrentValue.MaxFallbackBoxes);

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
                logger.LogError(ex, "MaintenanceFallback cycle failed");
                notifications.OpsError(Foundry.Core.Services.Slack.SlackChannelKind.Systems, "MaintenanceFallback cycle failed", ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>
    /// One guard cycle. Guarded so the whole thing is a no-op while disabled; resolves a fresh DB scope; never
    /// throws (the caller's try/catch is a backstop). Determines overdue-ness, ensures the maintenance task(s)
    /// exist when overdue, and escalates to a single fallback box only when a task has been starved.
    /// </summary>
    internal async Task RunCycleAsync(CancellationToken ct)
    {
        var opts = maintenanceOptions.CurrentValue;

        // INERT unless enabled. Nothing is checked, enqueued, or provisioned otherwise.
        if (!opts.Enabled)
        {
            return;
        }

        var now = clock.GetUtcNow().UtcDateTime;

        // 1) FRESHNESS  -  the base bundle's last-write time vs the staleness threshold.
        var overdue = IsBundleOverdue(opts, now, out var bundleAgeHours, out var bundlePath);
        _overdue = overdue;

        if (!overdue)
        {
            logger.LogDebug(
                "MaintenanceFallback: base bundle at {Path} is fresh ({Age}); nothing to do.",
                bundlePath, bundleAgeHours is { } h ? $"{h:0.0}h old" : "present");
            return;
        }

        logger.LogInformation(
            "MaintenanceFallback: base maintenance is OVERDUE (bundle {State}, threshold {Stale}h).",
            bundleAgeHours is { } a ? $"{a:0.0}h old" : "missing", opts.StalenessThresholdHours);

        // 2) ENQUEUE  -  ensure a maintenance backfill task exists (idempotent per stable per-day occurrence key).
        //    On an idle farm this alone gets the work done (backfill runs it for free, no provisioning).
        await EnsureMaintenanceTasksEnqueuedAsync(now, ct);

        // 3) BUSY-FARM ESCALATION  -  only when explicitly opted in (Hyperstack on + a positive busy threshold).
        if (!opts.EscalationEnabled || !hyperstackOptions.CurrentValue.Enabled)
        {
            return;
        }

        await TryEscalateAsync(opts, now, ct);
    }

    /// <summary>
    /// True when the base bundle is missing, or its last-write time is older than the staleness threshold.
    /// Also yields the bundle's age in hours (null when missing) and the resolved path, for logging.
    /// </summary>
    private bool IsBundleOverdue(MaintenanceOptions opts, DateTime now, out double? ageHours, out string bundlePath)
    {
        bundlePath = ResolveBundlePath();
        if (!File.Exists(bundlePath))
        {
            ageHours = null;
            return true;
        }

        var lastWriteUtc = File.GetLastWriteTimeUtc(bundlePath);
        var age = now - lastWriteUtc;
        ageHours = age.TotalHours;
        return age > opts.StalenessThreshold;
    }

    /// <summary>
    /// Resolve <c>{ArtifactsDir}/{BaseBundleName}.tar.gz</c> exactly as the <see cref="BaseBundlePublishExecutor"/>
    /// does (the artifacts dir is relative to the content root) so the guard checks the SAME file the producer writes.
    /// </summary>
    private string ResolveBundlePath()
    {
        var opts = backfillOptions.CurrentValue;
        var root = opts.ArtifactsDirectory;
        if (!Path.IsPathRooted(root))
        {
            root = Path.Combine(env.ContentRootPath, root);
        }
        var name = string.IsNullOrWhiteSpace(opts.BaseBundleName) ? "base-bundle/all" : opts.BaseBundleName.Trim().Trim('/');
        return Path.GetFullPath(Path.Combine(root, name + ".tar.gz"));
    }

    /// <summary>
    /// Ensure a maintenance Backfill task exists for each maintenance job (BaseBundlePublish + BaseTreeRefresh),
    /// idempotent via a stable per-day occurrence key (reusing the planner's <c>maint:&lt;target&gt;:&lt;slot&gt;</c>
    /// scheme). A task is only created when no Queued/Running/Completed task already carries that key, so two
    /// cycles never double-enqueue the same occurrence. The occurrence is enqueued immediately runnable (no
    /// EarliestStartUtc floor)  -  this is overdue work, not a pull-forward.
    /// </summary>
    private async Task EnsureMaintenanceTasksEnqueuedAsync(DateTime now, CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var queue = scope.ServiceProvider.GetRequiredService<IBackfillQueue>();

        // Anchor the occurrence key to the current UTC day so a still-overdue bundle re-enqueues at most once a
        // day (rather than once a cycle); the planner uses the same midnight-UTC cadence anchor.
        var slot = new DateTime(now.Year, now.Month, now.Day, 0, 0, 0, DateTimeKind.Utc);

        foreach (var (target, kind) in MaintenanceJobs)
        {
            var key = OccurrenceKey(target, slot);
            if (await queue.HasActiveOccurrenceAsync(key, ct))
            {
                continue; // already Queued/Running/Completed for today  -  don't duplicate
            }

            await queue.EnqueueScheduledAsync(kind, key, dueUtc: now, earliestStartUtc: now, payload: null, ct: ct);
            logger.LogInformation(
                "MaintenanceFallback: enqueued overdue maintenance task '{Key}' ({Kind}); it runs on the next idle/"
                + "spot capacity (free on an idle farm).",
                key, kind);
        }
    }

    /// <summary>
    /// BUSY-FARM ESCALATION. Provision ONE cheap spot box (tier <c>cpu</c> + Testing) ONLY when a maintenance
    /// task has been Queued-but-never-Running for >= <see cref="MaintenanceOptions.ProvisionWhenBusyMinutes"/>
    /// (the farm has been continuously too busy for backfill to ever pick it up), AND we are below
    /// <c>AutoScaling:MaxBoxes</c>, AND fewer than <see cref="MaintenanceOptions.MaxFallbackBoxes"/> fallback
    /// boxes already exist. Never throws out of the cycle; NoCapacity => logged + retried next cycle.
    /// </summary>
    private async Task TryEscalateAsync(MaintenanceOptions opts, DateTime now, CancellationToken ct)
    {
        int totalCloudBoxes;
        int fallbackBoxes;
        DateTime? oldestStarvedCreatedUtc;
        using (var scope = scopeFactory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            // Current cloud fleet: enabled Remote rows with a provider box id (the same notion the scaler/reaper
            // count). A fallback box is one provisioned at the cpu tier  -  counted via its row's Tier, so we need
            // no new column to avoid spawning a second.
            var rows = await db.RemoteServers
                .AsNoTracking()
                .Where(s => s.Enabled && s.Kind == RemoteServerKind.Remote && s.CloudBoxId != null)
                .Select(s => new { s.Tier })
                .ToListAsync(ct);
            totalCloudBoxes = rows.Count;
            fallbackBoxes = rows.Count(r => string.Equals(r.Tier, FallbackTier, StringComparison.OrdinalIgnoreCase));

            // The oldest maintenance task that is still Queued and has NEVER been claimed (Running)  -  i.e. no
            // idle/spot box ever picked it up. ClaimedByAgentId/LeaseUntilUtc are non-null once a box has run it;
            // a never-claimed task has both null and Attempts==0. Its CreatedUtc age is the starvation measure.
            oldestStarvedCreatedUtc = await db.BackfillTasks
                .Where(t => t.Status == BackfillStatus.Queued
                            && (t.Kind == BackfillKind.BaseBundlePublish || t.Kind == BackfillKind.BaseTreeRefresh)
                            && t.OccurrenceKey != null
                            && t.ClaimedByAgentId == null
                            && t.LeaseUntilUtc == null
                            && t.Attempts == 0)
                .OrderBy(t => t.CreatedUtc)
                .Select(t => (DateTime?)t.CreatedUtc)
                .FirstOrDefaultAsync(ct);
        }

        // No starved maintenance task => either backfill already picked it up (good) or none is enqueued; nothing
        // to escalate. The escalation exists ONLY to give a starved task somewhere to run.
        if (oldestStarvedCreatedUtc is not { } createdUtc)
        {
            logger.LogDebug("MaintenanceFallback: no Queued-but-never-Running maintenance task; no escalation needed.");
            return;
        }

        var starvedFor = now - createdUtc;
        if (starvedFor < opts.ProvisionWhenBusy)
        {
            logger.LogDebug(
                "MaintenanceFallback: maintenance task starved for {Starved} (< {Threshold}m); waiting before escalating.",
                FormatSpan(starvedFor), opts.ProvisionWhenBusyMinutes);
            return;
        }

        // Don't spawn a second fallback box, and never exceed the scaler's MaxBoxes ceiling.
        if (fallbackBoxes >= opts.EffectiveMaxFallbackBoxes)
        {
            logger.LogInformation(
                "MaintenanceFallback: {Count} fallback box(es) already exist (max {Max}); not provisioning another.",
                fallbackBoxes, opts.EffectiveMaxFallbackBoxes);
            return;
        }

        var maxBoxes = scalingOptions.CurrentValue.MaxBoxes;
        if (totalCloudBoxes >= maxBoxes)
        {
            logger.LogWarning(
                "MaintenanceFallback: maintenance starved for {Starved} but the fleet is at MaxBoxes {Max} "
                + "({Total} box(es)); not provisioning a fallback box. Maintenance stays Queued.",
                FormatSpan(starvedFor), maxBoxes, totalCloudBoxes);
            return;
        }

        logger.LogInformation(
            "MaintenanceFallback: maintenance has been STARVED for {Starved} (>= {Threshold}m) on a busy farm -> "
            + "provisioning ONE fallback box (tier '{Tier}', Testing job class => spot/cheap, <=$0.50 cap) so the "
            + "backfill executors have somewhere to run. The reaper tears it down once idle past the floor.",
            FormatSpan(starvedFor), opts.ProvisionWhenBusyMinutes, FallbackTier);

        try
        {
            var outcome = await provisioner.ProvisionForTierAsync(FallbackTier, BuildJobClass.Testing, ct);
            if (outcome.Succeeded)
            {
                logger.LogInformation(
                    "MaintenanceFallback: provisioned fallback box (agent {Agent}, ${Cost}/hr). Backfill will run "
                    + "the overdue maintenance on it; the reaper reaps it when idle past the floor.",
                    outcome.AgentId, outcome.HourlyCost);
            }
            else
            {
                logger.LogWarning(
                    "MaintenanceFallback: fallback provisioning found NO CAPACITY ({Reasons}); will retry next cycle. "
                    + "Maintenance stays Queued.",
                    outcome.Reasons.Count);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "MaintenanceFallback: fallback provisioning threw; treated as no-capacity (retry next cycle).");
            notifications.OpsError(Foundry.Core.Services.Slack.SlackChannelKind.Systems, "MaintenanceFallback: fallback provisioning threw", ex);
        }
    }

    /// <summary>A stable per-occurrence key: <c>maint:&lt;target&gt;:&lt;slot(round-trip)&gt;</c> (same scheme the planner uses).</summary>
    private static string OccurrenceKey(string target, DateTime slot) => $"maint:{target}:{slot:O}";

    /// <summary>Compact human span for logs (e.g. "12.3m" / "2.1h").</summary>
    private static string FormatSpan(TimeSpan span)
        => span.TotalHours >= 1 ? $"{span.TotalHours:0.0}h" : $"{span.TotalMinutes:0.0}m";
}
