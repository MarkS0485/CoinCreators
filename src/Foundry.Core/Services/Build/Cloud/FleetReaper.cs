using Foundry.Core.Data;
using Foundry.Core.Models.Build;
using Foundry.Core.Services.Forge;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Services.Build.Cloud;

/// <summary>
/// The INDEPENDENT reaper + cost guard (P4): the cost-leak backstop that works even if the
/// <see cref="FarmScaler"/> or the DB state is wrong. Unlike the scaler  -  which is DB-driven  -  the reaper's
/// source of truth is the CLOUD PROVIDER's live fleet (what is ACTUALLY costing money), identified by the box
/// NAME PREFIX <see cref="ReaperOptions.BoxNamePrefix"/> (the provider drops key=value labels, so labels can
/// no longer identify our boxes). It cross-references that against the DB by <see cref="RemoteServer.CloudBoxId"/>
/// and reaps anything that no longer has a legitimate, in-window, enabled row backing it. A box's age comes
/// from the provider <c>created_at</c> timestamp, falling back to the DB row's provision time.
///
/// GATED: it makes provider API calls, so a cycle is a NO-OP unless BOTH <see cref="ReaperOptions.Enabled"/>
/// AND <see cref="HyperstackOptions.Enabled"/> are true. With the shipped defaults Hyperstack is off, so the
/// reaper is registered but every cycle returns immediately.
///
/// What it REAPS (terminates the provider box + mirrors the full teardown):
/// <list type="bullet">
/// <item>ORPHAN  -  a labelled provider box with NO matching enabled DB row, older than
/// <see cref="ReaperOptions.OrphanGraceMinutes"/> (a leaked box: a crash between create and DB upsert, or a
/// lost DB). The grace window protects a box that is mid-provision / still dialling in.</item>
/// <item>HARD CAP  -  ANY forge-build box older than <see cref="ReaperOptions.MaxLifetimeMinutes"/>, regardless
/// of state (the runaway guard), even one with a healthy row.</item>
/// <item>STALE ROW  -  a provider box whose DB row exists but is marked terminated/disabled (a failed earlier
/// teardown left the VM alive).</item>
/// </list>
///
/// What it RECONCILES (DB-only, no provider delete needed):
/// <list type="bullet">
/// <item>VANISHED  -  an enabled DB cloud row whose <see cref="RemoteServer.CloudBoxId"/> is NOT in the provider
/// list (the box was deleted out-of-band). The row is marked terminated so the DB stops counting phantom capacity.</item>
/// </list>
///
/// What it NEVER touches: a healthy box that is within <see cref="ReaperOptions.MaxLifetimeMinutes"/>, has a
/// matching ENABLED DB row, and is not flagged terminated  -  that is the <see cref="FarmScaler"/>'s responsibility.
///
/// COST GUARD: each cycle it sums the hourly cost of the live forge-build boxes; if the total exceeds
/// <see cref="ReaperOptions.HourlySpendCeiling"/> it logs an ALARM with the breakdown. It does NOT kill healthy,
/// in-budget paid boxes to meet the ceiling  -  the ceiling is an alarm + a signal to stop scaling up.
/// </summary>
public sealed class FleetReaper(
    IServiceScopeFactory scopeFactory,
    ICloudProvisioner cloudProvisioner,
    ICloudAgentSecretStore secretStore,
    IFlavorPriceBook priceBook,
    IOptionsMonitor<ReaperOptions> reaperOptions,
    IOptionsMonitor<HyperstackOptions> hyperstackOptions,
    IHostEnvironment environment,
    TimeProvider clock,
    Foundry.Core.Services.Notifications.NotificationDispatcher notifications,
    Foundry.Core.Services.Diagnostics.IWorkerHeartbeatRegistry heartbeats,
    ILogger<FleetReaper> logger) : BackgroundService
{
    /// <summary>The worker name reported to the heartbeat registry (admin "Worker health" board).</summary>
    private const string HeartbeatName = "FleetReaper";

    /// <summary>
    /// The role label the allocator still STAMPS on every build box (future-proof)  -  but the provider currently
    /// DROPS key=value labels on create, so the reaper no longer uses this to identify or filter boxes. Box
    /// identification is by NAME PREFIX (<see cref="ReaperOptions.BoxNamePrefix"/>) instead.
    /// </summary>
    public const string RoleLabel = "role=forge-build";

    /// <summary>The prefix of the tier label (e.g. <c>tier=small</c>)  -  a best-effort cost-estimation basis for an orphan with no row (only present if the provider ever round-trips labels).</summary>
    private const string TierLabelPrefix = "tier=";

    /// <summary>The most recent computed total $/hr across live forge-build boxes (for an optional admin view). 0 until first cycle.</summary>
    public decimal CurrentHourlySpend { get; private set; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var poll = reaperOptions.CurrentValue.PollInterval;
        using var timer = new PeriodicTimer(poll);

        var startOpts = reaperOptions.CurrentValue;
        var startReapOrphans = startOpts.ReapOrphans && (!environment.IsDevelopment() || startOpts.ReapOrphansInDev);
        logger.LogInformation(
            "FleetReaper started: poll {Poll}s, OrphanGrace {Grace}m, MaxLifetime {Cap}m, SpendCeiling ${Ceiling}/hr. "
            + "Env {Env}; orphan-reaping {OrphanState} (ReapOrphans={ReapOrphans}, ReapOrphansInDev={ReapOrphansInDev}). "
            + "INERT unless both Reaper:Enabled and Hyperstack:Enabled are true.",
            poll.TotalSeconds,
            startOpts.OrphanGraceMinutes,
            startOpts.MaxLifetimeMinutes,
            startOpts.HourlySpendCeiling,
            environment.EnvironmentName,
            startReapOrphans ? "ON" : "OFF (no-DB-row boxes spared, incl. past hard-cap)",
            startOpts.ReapOrphans,
            startOpts.ReapOrphansInDev);

        do
        {
            try
            {
                await RunCycleAsync(stoppingToken);
                var enabled = reaperOptions.CurrentValue.Enabled && hyperstackOptions.CurrentValue.Enabled;
                heartbeats.Beat(HeartbeatName, enabled
                    ? $"swept fleet (${CurrentHourlySpend:0.##}/hr)"
                    : "inert (Reaper/Hyperstack disabled)");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "FleetReaper cycle failed");
                heartbeats.Error(HeartbeatName, ex.Message);
                notifications.OpsError(Foundry.Core.Services.Slack.SlackChannelKind.Systems, "FleetReaper cycle failed", ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>
    /// One reaper cycle. Guarded so the whole thing is a no-op while disabled; every provider/DB interaction
    /// is wrapped so a single failing box never aborts the sweep. Internal so tests can drive it directly.
    /// </summary>
    internal async Task RunCycleAsync(CancellationToken ct)
    {
        var opts = reaperOptions.CurrentValue;

        // GATED: the reaper makes provider API calls, so it is a no-op unless BOTH flags are on.
        if (!opts.Enabled || !hyperstackOptions.CurrentValue.Enabled)
        {
            return;
        }

        // 1) The provider fleet IS the source of truth for what is costing money  -  independent of the DB.
        //    The provider drops key=value labels, so we list the WHOLE account and identify OUR boxes by NAME
        //    PREFIX (forge-...), not by labels. The labelFilter arg is passed for compatibility but is ignored.
        IReadOnlyList<CloudBoxResult> allBoxes;
        try
        {
            allBoxes = await cloudProvisioner.ListAsync(RoleLabel, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Cannot enumerate the fleet this cycle  -  do nothing destructive (better to under-reap than to
            // act on a partial/empty list and wrongly believe rows have vanished). Retry next tick.
            logger.LogError(ex, "FleetReaper: could not list the provider fleet; skipping this cycle.");
            notifications.OpsError(Foundry.Core.Services.Slack.SlackChannelKind.Systems, "FleetReaper: could not list the provider fleet", ex);
            return;
        }

        // Keep only OUR boxes: those whose provider NAME starts with the configured prefix (case-insensitive).
        // A non-forge-prefixed box in the account is ignored entirely  -  never reaped, never costed.
        var prefix = opts.BoxNamePrefix;
        var liveBoxes = allBoxes
            .Where(b => !string.IsNullOrWhiteSpace(b.Name)
                        && b.Name!.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var now = clock.GetUtcNow().UtcDateTime;

        // EFFECTIVE orphan-reaping: ReapOrphans && (!IsDevelopment || ReapOrphansInDev). When this is FALSE the
        // reaper never issues a provider DELETE for a box it cannot tie to an enabled DB row  -  this spares the
        // developer's own build box (which has no DB row and would otherwise look like an orphan) in dev, and
        // also honours an operator turning ReapOrphans off in any environment. Boxes WITH a matching enabled row
        // keep full normal treatment (hard-cap / stale / drain), and the VANISHED-reconcile path (DB cleanup
        // only, no provider delete) is unaffected and runs regardless.
        var isDev = environment.IsDevelopment();
        var reapOrphans = opts.ReapOrphans && (!isDev || opts.ReapOrphansInDev);

        // 2) Snapshot the enabled cloud DB rows once, keyed by CloudBoxId, for cross-referencing both directions.
        var dbRows = await LoadCloudRowsAsync(ct);
        var enabledByBoxId = dbRows
            .Where(r => r.Enabled && !string.IsNullOrWhiteSpace(r.CloudBoxId))
            .ToDictionary(r => r.CloudBoxId!, StringComparer.Ordinal);
        var anyRowByBoxId = dbRows
            .Where(r => !string.IsNullOrWhiteSpace(r.CloudBoxId))
            .GroupBy(r => r.CloudBoxId!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        // 3) Sweep each live provider box (the thing actually billing). Per-box try/catch: one failure never
        //    aborts the cycle. Track which live boxes survive for the cost-guard sum.
        var liveBoxIds = new HashSet<string>(StringComparer.Ordinal);
        var survivors = new List<CloudBoxResult>();

        foreach (var box in liveBoxes)
        {
            if (string.IsNullOrWhiteSpace(box.BoxId))
            {
                continue;
            }
            liveBoxIds.Add(box.BoxId);

            try
            {
                var reaped = await EvaluateAndReapAsync(box, enabledByBoxId, anyRowByBoxId, opts, reapOrphans, isDev, now, ct);
                if (!reaped)
                {
                    survivors.Add(box);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // A failure terminating one box must not stop the sweep of the rest.
                logger.LogError(ex, "FleetReaper: evaluating/terminating box {BoxId} threw; continuing.", box.BoxId);
                notifications.OpsError(Foundry.Core.Services.Slack.SlackChannelKind.Systems, $"FleetReaper: evaluating/terminating box {box.BoxId} threw", ex);
                survivors.Add(box); // unknown outcome  -  count it toward spend so we don't under-report
            }
        }

        // 4) RECONCILE the other direction: enabled rows whose box is no longer in the provider list (deleted
        //    out-of-band). Mark them terminated so the DB stops counting phantom capacity. No provider delete.
        foreach (var row in dbRows.Where(r => r.Enabled && !string.IsNullOrWhiteSpace(r.CloudBoxId)))
        {
            if (liveBoxIds.Contains(row.CloudBoxId!))
            {
                continue;
            }
            try
            {
                // A SPOT box can be reclaimed by the provider WITHOUT notice, so its disappearance is EXPECTED  -
                // log it at INFO (not the WARNING/alarm path used for an out-of-band deletion of an on-demand box).
                // Either way the reconcile is IDENTICAL: mark terminated + invalidate secret + requeue backfill.
                if (row.IsSpot)
                {
                    logger.LogInformation(
                        "FleetReaper: RECLAIM  -  spot cloud row #{ServerId} (box {BoxId}, agent {Agent}) has no matching "
                        + "provider box; this is an EXPECTED spot reclamation. Reconciling (terminate + requeue backfill); "
                        + "a new box resumes the requeued work.",
                        row.Id, row.CloudBoxId, row.AgentId);
                }
                else
                {
                    logger.LogWarning(
                        "FleetReaper: RECONCILE  -  enabled cloud row #{ServerId} (box {BoxId}, agent {Agent}) has no "
                        + "matching provider box (deleted out-of-band); marking it terminated.",
                        row.Id, row.CloudBoxId, row.AgentId);
                }
                // No provider delete (the box is already gone), but mirror the rest of the teardown so the DB
                // stops counting phantom capacity and the per-box secret + any held backfill are released.
                await InvalidateSecretAsync(row.AgentId, ct);
                await MarkRowTerminatedAsync(row.CloudBoxId!, row.AgentId, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "FleetReaper: reconciling vanished box {BoxId} threw; continuing.", row.CloudBoxId);
                notifications.OpsError(Foundry.Core.Services.Slack.SlackChannelKind.Systems, $"FleetReaper: reconciling vanished box {row.CloudBoxId} threw", ex);
            }
        }

        // 5) COST GUARD  -  sum the hourly cost of the SURVIVING live forge-build boxes and alarm over the ceiling.
        await RunCostGuardAsync(survivors, anyRowByBoxId, opts, ct);
    }

    /// <summary>
    /// Decide a single live box's fate and reap it if due. Returns true when the box was terminated (so the
    /// caller excludes it from the cost-guard sum). The predicates, in priority order:
    /// <list type="number">
    /// <item>HARD CAP  -  older than MaxLifetime => terminate regardless of DB state.</item>
    /// <item>STALE ROW  -  a row exists but it is disabled/terminated => terminate (failed earlier teardown).</item>
    /// <item>ORPHAN  -  no enabled row AND older than the orphan grace => terminate (leaked box).</item>
    /// </list>
    /// Otherwise the box is healthy and in-window with an enabled row  -  SPARED (the scaler owns it).
    /// </summary>
    private async Task<bool> EvaluateAndReapAsync(
        CloudBoxResult box,
        IReadOnlyDictionary<string, RemoteServer> enabledByBoxId,
        IReadOnlyDictionary<string, RemoteServer> anyRowByBoxId,
        ReaperOptions opts,
        bool reapOrphans,
        bool isDev,
        DateTime now,
        CancellationToken ct)
    {
        var enabledRow = enabledByBoxId.GetValueOrDefault(box.BoxId);
        var anyRow = anyRowByBoxId.GetValueOrDefault(box.BoxId);
        var age = AgeOf(box, anyRow, now);

        // A box we cannot tie to ANY DB row is an ORPHAN / unknown box. When orphan-reaping is DISABLED (dev, or
        // ReapOrphans=false) we NEVER issue a provider DELETE for such a box  -  and this guard sits AHEAD of the
        // hard-cap predicate so even a no-row box past MaxLifetime is spared. A box WITH a DB row (enabled OR a
        // stale/disabled one) is a KNOWN box and falls through to full normal treatment below.
        if (anyRow is null && !reapOrphans)
        {
            logger.LogInformation(
                "FleetReaper: SKIP  -  box {BoxId} has NO matching DB row (orphan/unknown) and orphan-reaping is "
                + "disabled ({Reason}); leaving it (no provider DELETE). Age {Age}.",
                box.BoxId,
                isDev && opts.ReapOrphans ? "Development environment" : "ReapOrphans=false",
                age is { } a ? FormatAge(a) : "unknown");
            return false;
        }

        // 1) HARD CAP  -  the runaway guard. ANY forge-build box older than the cap dies regardless of state.
        if (age is { } a1 && a1 >= opts.MaxLifetime)
        {
            logger.LogError(
                "FleetReaper: HARD-CAP kill  -  box {BoxId} (agent {Agent}) age {Age} >= MaxLifetime {Cap}m; "
                + "terminating regardless of DB state (runaway guard).",
                box.BoxId, anyRow?.AgentId, FormatAge(a1), opts.MaxLifetimeMinutes);
            return await TerminateAsync(box.BoxId, anyRow?.AgentId, anyRow is not null, ct);
        }

        // 2) STALE ROW  -  a row exists but it is disabled/terminated, yet the VM is still alive. Failed teardown.
        if (anyRow is not null && enabledRow is null)
        {
            logger.LogWarning(
                "FleetReaper: STALE-ROW kill  -  box {BoxId} (agent {Agent}) has a terminated/disabled DB row but "
                + "the VM is still alive (failed earlier teardown); terminating.",
                box.BoxId, anyRow.AgentId);
            return await TerminateAsync(box.BoxId, anyRow.AgentId, hasRow: true, ct);
        }

        // 3) ORPHAN  -  no enabled DB row at all. Reap once past the grace window (protects mid-provision boxes).
        if (enabledRow is null)
        {
            if (age is { } a3 && a3 < opts.OrphanGrace)
            {
                logger.LogInformation(
                    "FleetReaper: orphan box {BoxId} age {Age} still within {Grace}m grace; leaving it (may be "
                    + "mid-provision / dialling in).",
                    box.BoxId, FormatAge(a3), opts.OrphanGraceMinutes);
                return false;
            }

            logger.LogWarning(
                "FleetReaper: ORPHAN kill  -  box {BoxId} has NO enabled DB row and age {Age} > {Grace}m grace "
                + "(leaked box: crash between create and DB upsert, or DB lost); terminating.",
                box.BoxId, age is { } a ? FormatAge(a) : "unknown", opts.OrphanGraceMinutes);
            return await TerminateAsync(box.BoxId, anyRow?.AgentId, anyRow is not null, ct);
        }

        // Healthy, in-window, enabled row  -  SPARED. This is the FarmScaler's responsibility, not the reaper's.
        return false;
    }

    /// <summary>
    /// COST GUARD: sum the hourly cost of the live forge-build boxes (mapping each via its DB row's tier -> the
    /// configured tier's primary candidate -> the price book; falling back to the box's <c>tier</c> label, then
    /// the smallest configured tier, when no row exists  -  logging the basis). ALARMS over the ceiling but never
    /// kills a healthy paid box to enforce it.
    /// </summary>
    private async Task RunCostGuardAsync(
        IReadOnlyList<CloudBoxResult> liveBoxes,
        IReadOnlyDictionary<string, RemoteServer> anyRowByBoxId,
        ReaperOptions opts,
        CancellationToken ct)
    {
        var hyper = hyperstackOptions.CurrentValue;
        decimal total = 0m;
        var breakdown = new List<string>();

        foreach (var box in liveBoxes)
        {
            var (cost, basis) = await EstimateHourlyCostAsync(box, anyRowByBoxId.GetValueOrDefault(box.BoxId), hyper, ct);
            total += cost;
            breakdown.Add($"{box.BoxId}=${cost:0.####}/hr ({basis})");
        }

        CurrentHourlySpend = total;

        if (total > opts.HourlySpendCeiling)
        {
            logger.LogError(
                "FleetReaper: COST ALARM  -  live forge-build fleet is ${Total}/hr across {Count} box(es), OVER the "
                + "${Ceiling}/hr ceiling. NOT killing healthy in-budget boxes (would abort in-flight builds); this "
                + "is a signal to stop scaling up. Breakdown: {Breakdown}",
                total, liveBoxes.Count, opts.HourlySpendCeiling, string.Join("; ", breakdown));
            notifications.OpsError(Foundry.Core.Services.Slack.SlackChannelKind.Systems,
                $":moneybag: COST ALARM  -  live forge fleet ${total}/hr across {liveBoxes.Count} box(es), over the ${opts.HourlySpendCeiling}/hr ceiling. Stop scaling up.");
        }
        else
        {
            logger.LogDebug(
                "FleetReaper: live forge-build fleet ${Total}/hr across {Count} box(es), within ${Ceiling}/hr ceiling.",
                total, liveBoxes.Count, opts.HourlySpendCeiling);
        }
    }

    /// <summary>
    /// Estimate one live box's $/hr for the cost-guard sum. Preference order for the tier: the box's enabled DB
    /// row's <see cref="RemoteServer.Tier"/>, else the box's <c>tier=</c> label, else the smallest configured
    /// tier. The tier resolves to its primary candidate, priced by the (always-available) price book. Returns
    /// the cost and a short human basis string for the breakdown log.
    /// </summary>
    private async Task<(decimal Cost, string Basis)> EstimateHourlyCostAsync(
        CloudBoxResult box, RemoteServer? row, HyperstackOptions hyper, CancellationToken ct)
    {
        var tierName = row?.Tier;
        var basis = "row.Tier";
        if (string.IsNullOrWhiteSpace(tierName))
        {
            tierName = LabelValue(box.Labels, TierLabelPrefix);
            basis = "tier label";
        }
        if (string.IsNullOrWhiteSpace(tierName) && hyper.Tiers.Count > 0)
        {
            // No row and no label: approximate at the smallest configured tier so the alarm errs conservatively low.
            tierName = hyper.Tiers.Keys.FirstOrDefault();
            basis = "smallest tier (no row/label)";
        }

        var tier = hyper.FindTier(tierName);
        var candidate = tier?.EffectiveCandidates().FirstOrDefault();
        if (candidate is null)
        {
            return (0m, "unknown tier -> $0");
        }

        var cost = await priceBook.HourlyCostAsync(candidate, ct);
        return (cost, $"{basis} '{tierName}'");
    }

    /// <summary>
    /// Tear a provider box down, mirroring the full teardown the scaler/operator perform  -  every step
    /// best-effort and guarded so an already-deleted box (404) or a failing step never aborts the cycle:
    /// DeleteAsync -> secretStore.InvalidateAsync(agentId) -> MarkCloudBoxTerminatedAsync(if a row exists) ->
    /// IBackfillQueue.RequeueLeasedForAsync(agentId).
    ///
    /// DELETE-DURING-BUILD: when the provider reports <see cref="DeleteOutcome.NotYetDeletable"/> (the box is
    /// still being created and refuses deletion), we LEAVE the box and its DB row untouched  -  no secret
    /// invalidate, no terminate-mark  -  so the box still reflects as alive and is RETRIED on a later cycle once
    /// it reaches ACTIVE. Returns true when the box was (or already is) gone; false when it must be retried.
    /// </summary>
    private async Task<bool> TerminateAsync(string boxId, string? agentId, bool hasRow, CancellationToken ct)
    {
        // 1) Provider delete. NotYetDeletable (still in BUILD) => leave everything and retry next cycle.
        //    Deleted / NotFound (already gone) => proceed with the full teardown. A genuine error is swallowed
        //    and treated as gone (the next cycle re-evaluates).
        DeleteOutcome outcome;
        try
        {
            outcome = await cloudProvisioner.DeleteAsync(boxId, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "FleetReaper: provider delete of box {BoxId} threw (treating as gone); continuing teardown.", boxId);
            outcome = DeleteOutcome.NotFound;
        }

        if (outcome == DeleteOutcome.NotYetDeletable)
        {
            logger.LogInformation(
                "FleetReaper: box {BoxId} (agent {Agent}) is still being created and cannot be deleted yet; "
                + "leaving it (and its DB row) for a later cycle.", boxId, agentId);
            return false;
        }

        // 2) Invalidate the per-box agent secret (when we know the agent id).
        await InvalidateSecretAsync(agentId, ct);

        // 3) Mark the DB row terminated + release any backfill it held (only when a row exists).
        if (hasRow)
        {
            await MarkRowTerminatedAsync(boxId, agentId, ct);
        }
        return true;
    }

    /// <summary>Invalidate a per-box agent secret  -  best-effort and guarded; a no-op when the agent id is unknown.</summary>
    private async Task InvalidateSecretAsync(string? agentId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(agentId))
        {
            return;
        }
        try
        {
            await secretStore.InvalidateAsync(agentId, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "FleetReaper: invalidating secret for agent {Agent} threw; continuing.", agentId);
            notifications.OpsError(Foundry.Core.Services.Slack.SlackChannelKind.Systems, $"FleetReaper: invalidating secret for agent {agentId} threw", ex);
        }
    }

    /// <summary>
    /// Mark a cloud box's DB row terminated and release any backfill tasks the box held  -  both best-effort and
    /// guarded. Shared by the reap teardown and the out-of-band RECONCILE path (where there is no provider delete).
    /// </summary>
    private async Task MarkRowTerminatedAsync(string boxId, string? agentId, CancellationToken ct)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var servers = scope.ServiceProvider.GetRequiredService<RemoteServerService>();
            await servers.MarkCloudBoxTerminatedAsync(boxId, ct);

            if (!string.IsNullOrWhiteSpace(agentId))
            {
                var backfill = scope.ServiceProvider.GetRequiredService<IBackfillQueue>();
                await backfill.RequeueLeasedForAsync(agentId, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "FleetReaper: marking box {BoxId} terminated threw.", boxId);
            notifications.OpsError(Foundry.Core.Services.Slack.SlackChannelKind.Systems, $"FleetReaper: marking box {boxId} terminated threw", ex);
        }
    }

    /// <summary>Load the enabled-or-not cloud rows (Remote, CloudBoxId set) in one scope, no tracking.</summary>
    private async Task<List<RemoteServer>> LoadCloudRowsAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.RemoteServers
            .AsNoTracking()
            .Where(s => s.Kind == RemoteServerKind.Remote && s.CloudBoxId != null)
            .ToListAsync(ct);
    }

    /// <summary>
    /// A box's age, preferring the provider <see cref="CloudBoxResult.CreatedAtUtc"/> (provider truth,
    /// independent of the DB), then the DB row's <see cref="RemoteServer.CloudProvisionedUtc"/>. The provider
    /// drops labels, so there is NO created-label fallback. Null when neither timestamp is available  -  in which
    /// case the box is treated as having UNKNOWN age (so it is not hard-capped, but an orphan with unknown age
    /// is still reaped, since a forge-prefixed box with no row and no readable created time is a leak).
    /// </summary>
    private static TimeSpan? AgeOf(CloudBoxResult box, RemoteServer? row, DateTime now)
    {
        var created = box.CreatedAtUtc ?? row?.CloudProvisionedUtc;
        if (created is not { } c)
        {
            return null;
        }
        var age = now - DateTime.SpecifyKind(c, DateTimeKind.Utc);
        return age < TimeSpan.Zero ? TimeSpan.Zero : age;
    }

    /// <summary>The value of the first label starting with <paramref name="prefix"/>, or null. Case-insensitive prefix.</summary>
    private static string? LabelValue(IReadOnlyList<string>? labels, string prefix)
    {
        if (labels is null)
        {
            return null;
        }
        foreach (var label in labels)
        {
            if (label is not null && label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return label[prefix.Length..].Trim();
            }
        }
        return null;
    }

    /// <summary>Compact human age for logs (e.g. "12.3m" / "2.1h").</summary>
    private static string FormatAge(TimeSpan age)
        => age.TotalHours >= 1
            ? $"{age.TotalHours:0.0}h"
            : $"{age.TotalMinutes:0.0}m";
}
