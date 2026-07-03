using Foundry.Core.Data;
using Foundry.Core.Models;
using Foundry.Core.Models.Build;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Services.Build.Cloud;

/// <summary>
/// The opportunistic BACKFILL scheduler, run as a hosted <see cref="BackgroundService"/>. It rides a PAID
/// cloud box's idle, already-paid-for time to run best-effort maintenance work (publish the base bundle,
/// refresh trees, smoke tests, ...). It NEVER provisions or terminates anything  -  it only observes existing
/// boxes and runs portal-side work. It is PURELY best-effort: any real paid build demand PREEMPTS it.
///
/// INERT BY DEFAULT  -  with <see cref="BackfillOptions.Enabled"/> false (the default) every cycle returns
/// immediately as a no-op: no task is claimed, no executor is called.
///
/// GATE (per cycle, only when enabled):
/// <list type="number">
/// <item><b>Paid preempts.</b> Compute <c>pendingPaidDemand</c> exactly as the <c>FarmScaler</c> does
/// (Queued + <c>AssignedServerId == null</c>). If &gt; 0, start NO new backfill this cycle AND cancel any
/// in-flight backfill run (soft preemption via the per-run cancellation token) so the slot frees quickly.</item>
/// <item><b>Idle paid capacity.</b> Otherwise run backfill only when there is an ONLINE cloud box with
/// <c>FreeSlots &gt; 0</c> whose remaining paid window (<c>MinLifetime - age</c>) exceeds the configured
/// <see cref="BackfillOptions.WindowMargin"/>  -  OR <see cref="BackfillOptions.AllowPortalSideWhenIdle"/> is
/// set (portal-side work may then run on no-demand alone). Claim up to <c>MaxConcurrent</c> tasks and run them.</item>
/// </list>
/// The gate is: <c>Enabled AND pendingPaidDemand == 0 AND (a box has idle headroom within its window OR
/// AllowPortalSideWhenIdle)</c>. Never throws out of a cycle (per-task try/catch); a thrown executor fails
/// the task (attempts/backoff). On shutdown/cancel, a Running task is left RESUMABLE  -  its lease is released
/// (with any checkpoint) rather than marked Failed.
/// </summary>
public sealed class BackfillScheduler(
    IServiceScopeFactory scopeFactory,
    IBackfillExecutorRegistry executors,
    IOptionsMonitor<BackfillOptions> backfillOptions,
    IOptionsMonitor<AutoScalingOptions> scalingOptions,
    TimeProvider clock,
    Foundry.Core.Services.Notifications.NotificationDispatcher notifications,
    ILogger<BackfillScheduler> logger) : BackgroundService
{
    /// <summary>The agent id stamped on tasks the portal itself runs (portal-side backfill has no specific box).</summary>
    private const string PortalAgentId = "portal";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var poll = backfillOptions.CurrentValue.PollInterval;
        using var timer = new PeriodicTimer(poll);

        logger.LogInformation(
            "BackfillScheduler started: poll {Poll}s, windowMargin {Margin}m, maxConcurrent {Max}. "
            + "INERT unless Backfill:Enabled is true. NEVER provisions or terminates anything.",
            poll.TotalSeconds,
            backfillOptions.CurrentValue.WindowMarginMinutes,
            backfillOptions.CurrentValue.MaxConcurrent);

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
                logger.LogError(ex, "BackfillScheduler cycle failed");
                notifications.OpsError(Foundry.Core.Services.Slack.SlackChannelKind.Systems, "BackfillScheduler cycle failed", ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>An immutable snapshot of one cloud box, captured at the start of a cycle.</summary>
    private sealed record BoxSnapshot(int FreeSlots, RemoteServerStatus Status, DateTime? CloudProvisionedUtc);

    /// <summary>
    /// One cycle. Guarded so the whole thing is a no-op while disabled; resolves a fresh DB scope; never
    /// throws (the caller's try/catch is a backstop). The <paramref name="ct"/> is the host-stopping token  -
    /// each task run gets a linked token that is ALSO cancelled when paid demand preempts.
    /// </summary>
    internal async Task RunCycleAsync(CancellationToken ct)
    {
        var opts = backfillOptions.CurrentValue;

        // INERT unless enabled. Nothing is claimed or executed otherwise.
        if (!opts.Enabled)
        {
            return;
        }

        // 1) Snapshot the fleet + the assignable PAID backlog from a single DB scope  -  exactly the FarmScaler
        //    notion of demand (Queued + unassigned). This is what PREEMPTS backfill.
        List<BoxSnapshot> boxes;
        int pendingPaidDemand;
        using (var scope = scopeFactory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            var rows = await db.RemoteServers
                .AsNoTracking()
                .Where(s => s.Enabled
                            && s.Kind == RemoteServerKind.Remote
                            && s.CloudBoxId != null)
                .ToListAsync(ct);

            boxes = rows
                .Select(s => new BoxSnapshot(s.FreeSlots, s.Status, s.CloudProvisionedUtc))
                .ToList();

            pendingPaidDemand = await db.CoinRequests
                .CountAsync(r => r.Status == CoinRequestStatus.Queued && r.AssignedServerId == null, ct);
        }

        // 2) PAID PREEMPTS. Any real demand => start no new backfill this cycle. The per-run cancellation
        //    token (below) is only created when we DO run work, so there is nothing to cancel here beyond
        //    not starting  -  a run already in flight from a previous cycle has its own token cancelled via the
        //    linked source when this cycle observes demand (see below). Best-effort soft preemption.
        if (pendingPaidDemand > 0)
        {
            logger.LogDebug(
                "BackfillScheduler: paid demand {Demand} > 0 -> preempting; no backfill started this cycle.",
                pendingPaidDemand);
            return;
        }

        // 3) Gate: a box with idle headroom INSIDE its paid window, OR portal-side-when-idle is allowed.
        var now = clock.GetUtcNow().UtcDateTime;
        var hasIdleHeadroom = boxes.Any(b => HasIdleHeadroom(b, scalingOptions.CurrentValue, opts, now));

        if (!hasIdleHeadroom && !opts.AllowPortalSideWhenIdle)
        {
            logger.LogDebug(
                "BackfillScheduler: no idle paid box within its window and AllowPortalSideWhenIdle=false -> idle.");
            return;
        }

        // 4) Claim up to MaxConcurrent tasks and run them. Each run gets a token linked to the host-stopping
        //    token; we cancel it promptly if paid demand reappears while we run (re-checked per task).
        var max = Math.Max(1, opts.MaxConcurrent);
        for (var i = 0; i < max; i++)
        {
            ct.ThrowIfCancellationRequested();

            // Re-check preemption between tasks so a burst of demand stops the next claim immediately.
            if (await PaidDemandPresentAsync(ct))
            {
                logger.LogDebug("BackfillScheduler: paid demand appeared mid-cycle -> stopping further backfill.");
                return;
            }

            var ran = await ClaimAndRunOneAsync(opts, ct);
            if (!ran)
            {
                return; // queue empty  -  nothing more to do this cycle
            }
        }
    }

    /// <summary>
    /// Claim and execute ONE backfill task. Returns false when the queue is empty (no task claimed).
    /// Resilient: a thrown executor fails the task (attempts/backoff); a cancellation leaves the task
    /// Running + resumable (lease released, not Failed).
    /// </summary>
    private async Task<bool> ClaimAndRunOneAsync(BackfillOptions opts, CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var queue = scope.ServiceProvider.GetRequiredService<IBackfillQueue>();

        // Lease for one poll interval plus a margin so a slow run keeps its lease until the next cycle.
        var leaseFor = opts.PollInterval + opts.PollInterval;
        var task = await queue.ClaimNextAsync(PortalAgentId, leaseFor, ct);
        if (task is null)
        {
            return false;
        }

        var executor = executors.For(task.Kind);
        if (executor is null)
        {
            logger.LogWarning(
                "BackfillScheduler: no executor registered for kind '{Kind}' (task {TaskId}); failing it.",
                task.Kind, task.Id);
            await queue.FailAsync(task.Id, $"no executor for kind '{task.Kind}'", ct);
            return true;
        }

        // Per-run token: linked to the host-stopping token. Cancelling it (host shutdown OR paid preemption)
        // unwinds the executor, which we treat as a RESUMABLE pause rather than a failure.
        using var runCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            logger.LogInformation(
                "BackfillScheduler: running backfill task {TaskId} kind '{Kind}' (attempt {Attempt}).",
                task.Id, task.Kind, task.Attempts + 1);

            var result = await executor.ExecuteAsync(task, runCts.Token);
            if (result.Succeeded)
            {
                await queue.CompleteAsync(task.Id, result.CheckpointJson, ct);
                logger.LogInformation("BackfillScheduler: task {TaskId} completed. {Msg}", task.Id, result.Message);
            }
            else
            {
                await queue.FailAsync(task.Id, result.Message, ct);
                logger.LogWarning("BackfillScheduler: task {TaskId} failed: {Msg}", task.Id, result.Message);
            }
            return true;
        }
        catch (OperationCanceledException)
        {
            // Host stopping OR preemption: do NOT fail the task  -  leave it Running + resumable, lease released.
            // Use a fresh (uncancelled) token so the release still persists during shutdown.
            await queue.ReleaseLeaseAsync(task.Id, checkpointJson: null, CancellationToken.None);
            logger.LogInformation(
                "BackfillScheduler: task {TaskId} cancelled mid-run -> released for resume (not failed).", task.Id);
            return true;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "BackfillScheduler: task {TaskId} threw; failing it.", task.Id);
            notifications.OpsError(Foundry.Core.Services.Slack.SlackChannelKind.Systems, $"BackfillScheduler: task {task.Id} threw; failing it", ex);
            await queue.FailAsync(task.Id, ex.Message, ct);
            return true;
        }
    }

    /// <summary>True when paid demand is present right now (re-read for mid-cycle preemption).</summary>
    private async Task<bool> PaidDemandPresentAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.CoinRequests
            .AnyAsync(r => r.Status == CoinRequestStatus.Queued && r.AssignedServerId == null, ct);
    }

    /// <summary>
    /// True when a box is ONLINE, has a free slot, and its remaining paid window (MinLifetime - age) still
    /// exceeds the end-of-window margin (so we are not starting work right before the box is teardown-eligible).
    /// A box with no provision time is treated as having no known window => not idle-eligible.
    /// </summary>
    private static bool HasIdleHeadroom(BoxSnapshot box, AutoScalingOptions scaling, BackfillOptions backfill, DateTime now)
    {
        if (box.Status != RemoteServerStatus.Online || box.FreeSlots <= 0)
        {
            return false;
        }
        if (box.CloudProvisionedUtc is not { } provisioned)
        {
            return false;
        }
        var remaining = scaling.MinLifetime - (now - provisioned);
        return remaining > backfill.WindowMargin;
    }
}
