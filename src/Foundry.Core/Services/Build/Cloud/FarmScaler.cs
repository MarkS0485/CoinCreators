using Foundry.Core.Data;
using Foundry.Core.Models;
using Foundry.Core.Models.Build;
using Foundry.Core.Services.Forge;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Services.Build.Cloud;

/// <summary>
/// The on-demand cloud build farm's autoscaling state machine, run as a hosted <see cref="BackgroundService"/>.
/// Each tick it snapshots the live cloud fleet + the assignable queued backlog and takes AT MOST one
/// provisioning action (no thundering herd) plus any lifecycle (drain/terminate) actions that are due.
///
/// INERT BY DEFAULT  -  the scaler does NOTHING (provisions nothing, terminates nothing) unless BOTH
/// <see cref="AutoScalingOptions.Enabled"/> AND <see cref="HyperstackOptions.Enabled"/> are true. With the
/// shipped defaults it is registered but every cycle returns immediately as a no-op.
///
/// Decision logic (one cycle per tick):
/// <list type="number">
/// <item>Snapshot the enabled cloud boxes (Kind=Remote, CloudBoxId set, not terminated) and compute the
/// assignable backlog (Queued + unassigned CoinRequests  -  the same notion the <c>BuildScheduler</c> uses;
/// Building is never double-counted).</item>
/// <item>If pendingDemand &lt;= the free slots across non-Draining boxes -> no scale-up; fall to lifecycle.</item>
/// <item>SCALE-UP (one action max): no boxes => provision the smallest tier; else a full box below the top
/// tier => drain-and-replace it with the next tier up; else every box is at the top tier and full and we are
/// below MaxBoxes => provision an additional smallest-tier box.</item>
/// <item>LIFECYCLE: terminate any Draining box with no in-flight work past its lifetime floor; drain a
/// surplus idle box once demand is zero and it is past its floor (we never keep a paid box we do not need).</item>
/// </list>
///
/// The 60-minute (configurable) lifetime floor is enforced everywhere a teardown could happen: a box is
/// NEVER terminated before <see cref="AutoScalingOptions.MinLifetime"/> has elapsed since
/// <see cref="RemoteServer.CloudProvisionedUtc"/>. Drain-and-replace marks the old full box Draining (the
/// scheduler then stops assigning to it) but DOES NOT force-terminate it early  -  it finishes its in-flight
/// jobs and is reaped here only once both InFlight==0 and the floor has passed.
/// </summary>
public sealed class FarmScaler(
    IServiceScopeFactory scopeFactory,
    IBuildBoxProvisioner provisioner,
    ICloudProvisioner cloudProvisioner,
    ICloudAgentSecretStore secretStore,
    IOptionsMonitor<AutoScalingOptions> scalingOptions,
    IOptionsMonitor<HyperstackOptions> hyperstackOptions,
    TimeProvider clock,
    Foundry.Core.Services.Notifications.NotificationDispatcher notifications,
    ILogger<FarmScaler> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var poll = scalingOptions.CurrentValue.PollInterval;
        using var timer = new PeriodicTimer(poll);

        logger.LogInformation(
            "FarmScaler started: poll {Poll}s, MinLifetime {Floor}m, MaxBoxes {Max}, tiers [{Tiers}]. "
            + "INERT unless both AutoScaling:Enabled and Hyperstack:Enabled are true.",
            poll.TotalSeconds,
            scalingOptions.CurrentValue.MinLifetimeMinutes,
            scalingOptions.CurrentValue.MaxBoxes,
            string.Join(", ", scalingOptions.CurrentValue.TierOrder));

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
                logger.LogError(ex, "FarmScaler cycle failed");
                notifications.OpsError(Foundry.Core.Services.Slack.SlackChannelKind.Systems, "FarmScaler cycle failed", ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>An immutable snapshot of one cloud box, captured at the start of a cycle.</summary>
    private sealed record BoxSnapshot(
        int ServerId,
        string? CloudBoxId,
        string? AgentId,
        string? Tier,
        int Capacity,
        int InFlight,
        int FreeSlots,
        RemoteServerStatus Status,
        DateTime? CloudProvisionedUtc)
    {
        public bool IsDraining => Status == RemoteServerStatus.Draining;
    }

    /// <summary>
    /// One cycle of the state machine. Guarded so the whole thing is a no-op while disabled; resolves a
    /// fresh DB scope; never throws (the caller's try/catch is a backstop).
    /// </summary>
    internal async Task RunCycleAsync(CancellationToken ct)
    {
        var opts = scalingOptions.CurrentValue;

        // INERT unless BOTH flags are enabled. Nothing is provisioned or terminated otherwise.
        if (!opts.Enabled || !hyperstackOptions.CurrentValue.Enabled)
        {
            return;
        }

        // 1) Snapshot the fleet + the assignable backlog from a single DB scope.
        List<BoxSnapshot> boxes;
        int pendingDemand;
        using (var scope = scopeFactory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            // Cloud boxes: enabled Remote rows with a provider box id that are not terminated. A terminated
            // box was disabled + flipped Offline by MarkCloudBoxTerminatedAsync, so Enabled==true excludes it.
            var rows = await db.RemoteServers
                .AsNoTracking()
                .Where(s => s.Enabled
                            && s.Kind == RemoteServerKind.Remote
                            && s.CloudBoxId != null)
                .ToListAsync(ct);

            boxes = rows
                .Select(s => new BoxSnapshot(
                    s.Id, s.CloudBoxId, s.AgentId, s.Tier,
                    s.Capacity, s.InFlight, s.FreeSlots, s.Status, s.CloudProvisionedUtc))
                .ToList();

            // Assignable backlog: Queued AND not yet assigned to any server  -  the same predicate the
            // BuildScheduler uses to pick work. Building (and already-assigned-but-Queued) is NOT counted.
            pendingDemand = await db.CoinRequests
                .CountAsync(r => r.Status == CoinRequestStatus.Queued && r.AssignedServerId == null, ct);
        }

        // 2) Free slots across boxes that can still take work (Draining boxes take none).
        var totalFreeSlots = boxes.Where(b => !b.IsDraining).Sum(b => b.FreeSlots);

        // 3) SCALE-UP  -  at most ONE provisioning action per cycle.
        if (pendingDemand > totalFreeSlots)
        {
            await TryScaleUpAsync(opts, boxes, pendingDemand, totalFreeSlots, ct);
        }

        // 5) LIFECYCLE / scale-down (DB-driven + idempotent; honours the lifetime floor).
        await RunLifecycleAsync(opts, boxes, pendingDemand, ct);
    }

    /// <summary>
    /// Pick the single scale-up action for this cycle and execute it. Provisioning never throws out of the
    /// cycle: a NoCapacity outcome is logged and the backlog is left Queued to retry next cycle.
    /// </summary>
    private async Task TryScaleUpAsync(
        AutoScalingOptions opts, List<BoxSnapshot> boxes, int pendingDemand, int totalFreeSlots, CancellationToken ct)
    {
        // a) No cloud boxes at all -> provision the smallest tier.
        if (boxes.Count == 0)
        {
            logger.LogInformation(
                "FarmScaler: backlog {Demand} with no cloud boxes -> provisioning smallest tier '{Tier}'.",
                pendingDemand, opts.SmallestTier);
            await ProvisionAsync(opts.SmallestTier, ct);
            return;
        }

        // b) A non-Draining FULL box below the largest tier -> drain-and-replace with the next tier up.
        var replaceable = boxes
            .Where(b => !b.IsDraining && b.FreeSlots == 0 && !opts.IsLargestTier(b.Tier))
            .Select(b => (Box: b, NextTier: opts.NextTierUp(b.Tier)))
            .FirstOrDefault(x => x.NextTier is not null);

        if (replaceable.Box is not null && replaceable.NextTier is not null)
        {
            logger.LogInformation(
                "FarmScaler: full box #{ServerId} (tier '{Tier}') with backlog {Demand} -> provisioning next "
                + "tier '{Next}' and draining the old box.",
                replaceable.Box.ServerId, replaceable.Box.Tier, pendingDemand, replaceable.NextTier);

            var outcome = await ProvisionAsync(replaceable.NextTier, ct);
            if (outcome.Succeeded)
            {
                // Only drain the old box once the replacement was actually provisioned. The scheduler stops
                // assigning to a Draining box; it finishes its in-flight jobs and is reaped at its floor.
                await MarkDrainingAsync(replaceable.Box.ServerId, ct);
            }
            return;
        }

        // c) Every box is at the largest tier and full, and we are below MaxBoxes -> add a smallest-tier box.
        var allLargestAndFull = boxes
            .Where(b => !b.IsDraining)
            .All(b => b.FreeSlots == 0 && opts.IsLargestTier(b.Tier));

        if (allLargestAndFull)
        {
            if (boxes.Count < opts.MaxBoxes)
            {
                logger.LogInformation(
                    "FarmScaler: all {Count} box(es) at largest tier and full with backlog {Demand}; below "
                    + "MaxBoxes {Max} -> provisioning an additional smallest-tier '{Tier}' box.",
                    boxes.Count, pendingDemand, opts.MaxBoxes, opts.SmallestTier);
                await ProvisionAsync(opts.SmallestTier, ct);
            }
            else
            {
                logger.LogWarning(
                    "FarmScaler: backlog {Demand} but at MaxBoxes {Max} (all largest tier and full); not "
                    + "provisioning. Jobs remain Queued.",
                    pendingDemand, opts.MaxBoxes);
            }
            return;
        }

        // Backlog exceeds free slots but no scale-up move applies this cycle (e.g. a freshly-provisioned box
        // is still Offline and will add slots once its agent dials in). Wait for the next tick.
        logger.LogDebug(
            "FarmScaler: backlog {Demand} > free slots {Free}, but no scale-up action applies this cycle "
            + "(likely waiting on a provisioning box to come Online).",
            pendingDemand, totalFreeSlots);
    }

    /// <summary>
    /// Provision one box for <paramref name="tier"/> (Paid job class). Resilient: a thrown provisioner
    /// surfaces as NoCapacity rather than escaping the cycle.
    /// </summary>
    private async Task<ProvisionOutcome> ProvisionAsync(string tier, CancellationToken ct)
    {
        try
        {
            var outcome = await provisioner.ProvisionForTierAsync(tier, BuildJobClass.Paid, ct);
            if (!outcome.Succeeded)
            {
                logger.LogWarning(
                    "FarmScaler: provisioning tier '{Tier}' found NO CAPACITY ({Reasons}); leaving the "
                    + "backlog Queued to retry next cycle.",
                    tier, outcome.Reasons.Count);
            }
            else
            {
                logger.LogInformation(
                    "FarmScaler: provisioned a '{Tier}' box (agent {Agent}, ${Cost}/hr); it will count once "
                    + "its agent dials in and comes Online.",
                    tier, outcome.AgentId, outcome.HourlyCost);
            }
            return outcome;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "FarmScaler: provisioning tier '{Tier}' threw; treated as no-capacity.", tier);
            notifications.OpsError(Foundry.Core.Services.Slack.SlackChannelKind.Systems, $"FarmScaler: provisioning tier '{tier}' threw", ex);
            return ProvisionOutcome.NoCapacity([]);
        }
    }

    /// <summary>
    /// Lifecycle / scale-down. Two DB-driven, idempotent actions, each honouring the lifetime floor:
    /// <list type="bullet">
    /// <item>terminate any Draining box that has drained (InFlight==0) and is past its floor;</item>
    /// <item>drain a SURPLUS idle non-Draining box (InFlight==0) when demand is zero and it is past its
    /// floor  -  but never the only/last box's worth of capacity is preserved; we explicitly allow going to
    /// zero boxes when there is genuinely no demand (no minimum fleet).</item>
    /// </list>
    /// </summary>
    private async Task RunLifecycleAsync(
        AutoScalingOptions opts, List<BoxSnapshot> boxes, int pendingDemand, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;

        // a) Terminate drained Draining boxes past the floor.
        foreach (var box in boxes.Where(b => b.IsDraining && b.InFlight == 0))
        {
            if (!FloorElapsed(box, opts, now))
            {
                logger.LogDebug(
                    "FarmScaler: Draining box #{ServerId} is drained but still within its {Floor}m lifetime "
                    + "floor; not terminating yet.",
                    box.ServerId, opts.MinLifetimeMinutes);
                continue;
            }
            await TerminateAsync(box, ct);
        }

        // b) Drain a surplus idle box when there is no demand at all and it is past its floor. This lets a
        //    box we no longer need wind down (and be terminated on a later cycle) instead of paying on. We
        //    allow the fleet to reach zero  -  there is no minimum.
        if (pendingDemand == 0)
        {
            foreach (var box in boxes.Where(b => !b.IsDraining && b.InFlight == 0))
            {
                if (!FloorElapsed(box, opts, now))
                {
                    continue;
                }
                logger.LogInformation(
                    "FarmScaler: idle surplus box #{ServerId} (tier '{Tier}') with zero demand and past its "
                    + "{Floor}m floor -> draining for teardown.",
                    box.ServerId, box.Tier, opts.MinLifetimeMinutes);
                await MarkDrainingAsync(box.ServerId, ct);
            }
        }
    }

    /// <summary>True when the box's lifetime floor has elapsed (or it carries no provision time  -  fail open to terminate).</summary>
    private static bool FloorElapsed(BoxSnapshot box, AutoScalingOptions opts, DateTime now)
        => box.CloudProvisionedUtc is not { } provisioned
           || now - provisioned >= opts.MinLifetime;

    /// <summary>
    /// Tear a cloud box down: delete the provider VM, invalidate its per-box agent secret, then mark the
    /// RemoteServer row terminated (disabled + Offline). Order matches the operator terminate action. Each
    /// step is resilient; a failure is logged and the cycle continues (the P4 reaper also enforces cleanup).
    /// </summary>
    private async Task TerminateAsync(BoxSnapshot box, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(box.CloudBoxId))
        {
            return;
        }

        logger.LogInformation(
            "FarmScaler: terminating drained cloud box #{ServerId} (cloudBoxId {BoxId}, agent {Agent}).",
            box.ServerId, box.CloudBoxId, box.AgentId);

        // Provider delete. NotYetDeletable (box still in BUILD) => leave the box AND its DB row intact and retry
        // on a later cycle  -  do NOT invalidate the secret or mark it terminated, so it still reflects as alive.
        // Deleted / NotFound (already gone) => proceed with the rest of the teardown. A genuine error is logged
        // and treated as gone (the reaper is the backstop).
        DeleteOutcome outcome;
        try
        {
            outcome = await cloudProvisioner.DeleteAsync(box.CloudBoxId, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "FarmScaler: provider delete of box {BoxId} threw; continuing teardown.", box.CloudBoxId);
            notifications.OpsError(Foundry.Core.Services.Slack.SlackChannelKind.Systems, $"FarmScaler: provider delete of box {box.CloudBoxId} threw", ex);
            outcome = DeleteOutcome.NotFound;
        }

        if (outcome == DeleteOutcome.NotYetDeletable)
        {
            logger.LogInformation(
                "FarmScaler: cloud box #{ServerId} (box {BoxId}) is still being created and cannot be deleted "
                + "yet; leaving it for a later cycle.", box.ServerId, box.CloudBoxId);
            return;
        }

        if (!string.IsNullOrWhiteSpace(box.AgentId))
        {
            try
            {
                await secretStore.InvalidateAsync(box.AgentId, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "FarmScaler: invalidating secret for agent {Agent} threw; continuing.", box.AgentId);
                notifications.OpsError(Foundry.Core.Services.Slack.SlackChannelKind.Systems, $"FarmScaler: invalidating secret for agent {box.AgentId} threw", ex);
            }
        }

        try
        {
            using var scope = scopeFactory.CreateScope();
            var servers = scope.ServiceProvider.GetRequiredService<RemoteServerService>();
            await servers.MarkCloudBoxTerminatedAsync(box.CloudBoxId, ct);

            // Release any opportunistic BACKFILL tasks this box held so they are not stranded (resumable on
            // another box). No-op when the backfill feature is off / the queue is empty.
            if (!string.IsNullOrWhiteSpace(box.AgentId))
            {
                var backfill = scope.ServiceProvider.GetRequiredService<IBackfillQueue>();
                await backfill.RequeueLeasedForAsync(box.AgentId, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "FarmScaler: marking box {BoxId} terminated threw.", box.CloudBoxId);
            notifications.OpsError(Foundry.Core.Services.Slack.SlackChannelKind.Systems, $"FarmScaler: marking box {box.CloudBoxId} terminated threw", ex);
        }
    }

    /// <summary>Flip a cloud box's row to Draining (no new assignments)  -  idempotent. Never throws out of the cycle.</summary>
    private async Task MarkDrainingAsync(int serverId, CancellationToken ct)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.RemoteServers
                .Where(s => s.Id == serverId && s.Status != RemoteServerStatus.Draining)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.Status, RemoteServerStatus.Draining)
                    .SetProperty(x => x.UpdatedUtc, clock.GetUtcNow().UtcDateTime), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "FarmScaler: marking server #{ServerId} Draining threw.", serverId);
            notifications.OpsError(Foundry.Core.Services.Slack.SlackChannelKind.Systems, $"FarmScaler: marking server #{serverId} Draining threw", ex);
        }
    }
}
