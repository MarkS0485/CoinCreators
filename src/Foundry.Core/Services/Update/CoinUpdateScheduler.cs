using System.Globalization;
using System.Text;
using System.Text.Json;
using Foundry.Core.Data;
using Foundry.Core.Models;
using Foundry.Core.Models.Recipe;
using Foundry.Core.Services.Build;
using Foundry.Core.Services.Forge;
using Foundry.Core.Services.Github;
using Foundry.Core.Services.Notifications;
using Foundry.Core.Services.Recipe;
using Foundry.Core.Services.Slack;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Services.Update;

/// <summary>
/// The scheduled "continuous update" worker (task #35): the feature the site advertises. Each paid
/// order on a maintenance plan gets its coin source/wallets re-derived against newer upstream on its
/// plan cadence  -  monthly monthly, weekly weekly, daily daily  -  at the SAME time each period
/// (clockwork). On each cycle it scans for orders that are paid, plan != None and due
/// (<see cref="Order.NextUpdateDueUtc"/> <= now), claims one atomically (an optimistic
/// <see cref="Order.UpdateClaimedUtc"/> lock so two scans can't double-run), and dispatches a Forge
/// <see cref="ForgeVerb.Update"/> job over the command channel (#34), streaming logs into the coin's
/// <see cref="CoinRequest.BuildLog"/>.
///
/// The three engine outcomes branch:
///  - <c>updated</c>/<c>uptodate</c> -> publish the regenerated source + emitted patch (changelog) +
///    rebuilt wallets to the coin's repo, record success, and advance <see cref="Order.NextUpdateDueUtc"/>
///    by one whole cadence FROM the due slot (stays aligned  -  never "now + cadence").
///  - <c>blocked-on-upstream</c> -> record the status and retry sooner (config; default +1 day) WITHOUT
///    advancing a full cadence; never charge/penalise.
///  - <c>failed</c> (incl. no agent / channel off / transport) -> record the error + status, retry after
///    a short backoff; never advance to a clean state silently. A failed update never burns a slot.
///
/// DISABLED by default and a graceful no-op when off or when no Forge agent is connected.
/// </summary>
public sealed class CoinUpdateScheduler(
    IServiceScopeFactory scopeFactory,
    IForgeDispatcher dispatcher,
    IOptionsMonitor<CoinUpdateOptions> options,
    NotificationDispatcher notifications,
    ILogger<CoinUpdateScheduler> logger) : BackgroundService
{
    private static readonly JsonSerializerOptions RecipeFormJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var opts = options.CurrentValue;
        if (!opts.Enabled)
        {
            logger.LogInformation(
                "CoinUpdateScheduler is DISABLED (CoinUpdate:Enabled=false)  -  no scheduled coin updates will run. " +
                "Enable it (and connect a Forge agent) to turn on clockwork rebuilds.");
            return;
        }

        var scan = TimeSpan.FromSeconds(Math.Max(30, opts.ScanIntervalSeconds));
        using var timer = new PeriodicTimer(scan);

        logger.LogInformation(
            "CoinUpdateScheduler started: scan every {Scan}s, claim timeout {Claim}m, blocked-retry {Blocked}d, failed-retry {Failed}h.",
            scan.TotalSeconds, opts.ClaimTimeoutMinutes, opts.BlockedRetryDays, opts.FailedRetryHours);

        do
        {
            try
            {
                await ReclaimStaleClaimsAsync(stoppingToken);
                await RunCycleAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "CoinUpdateScheduler cycle failed");
                notifications.EnqueueSlack(SlackChannelKind.Systems, $"CoinUpdateScheduler cycle failed: {ex.Message}", NotificationSeverity.Error);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Claim and run at most one due update per cycle (genesis/compile on the agent is heavy).</summary>
    private async Task RunCycleAsync(CancellationToken ct)
    {
        var claimedId = await ClaimNextDueAsync(ct);
        if (claimedId is null)
        {
            return; // nothing due
        }

        await RunUpdateAsync(claimedId.Value, ct);
    }

    /// <summary>
    /// Atomically claim the oldest-due scheduled-update order: Paid, plan schedules updates,
    /// <see cref="Order.NextUpdateDueUtc"/> <= now, and not already claimed. The claim is a single
    /// WHERE-guarded <c>ExecuteUpdateAsync</c> on <see cref="Order.UpdateClaimedUtc"/> whose affected-row
    /// count decides the winner  -  so two scans (or instances) can never both claim the same order.
    /// Returns the claimed order id, or null when nothing is due.
    /// </summary>
    private async Task<int?> ClaimNextDueAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = DateTime.UtcNow;

        for (var attempt = 0; attempt < 5; attempt++)
        {
            // EF can't translate the MaintenancePlan.SchedulesUpdates() extension, so exclude None explicitly.
            var candidate = await db.Orders
                .Where(o => o.Status == OrderStatus.Paid
                            && o.MaintenancePlan != MaintenancePlan.None
                            && o.NextUpdateDueUtc != null
                            && o.NextUpdateDueUtc <= now
                            && o.UpdateClaimedUtc == null
                            && o.CoinRequestId != null)
                .OrderBy(o => o.NextUpdateDueUtc)
                .Select(o => new { o.Id, o.OrderNumber, o.MaintenancePlan })
                .FirstOrDefaultAsync(ct);

            if (candidate is null)
            {
                return null; // nothing due
            }

            // Atomic claim: only the scan whose UPDATE flips UpdateClaimedUtc from null wins.
            var claimed = await db.Orders
                .Where(o => o.Id == candidate.Id && o.UpdateClaimedUtc == null)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.UpdateClaimedUtc, now), ct);

            if (claimed == 0)
            {
                continue; // another scan claimed it first  -  try the next due order
            }

            logger.LogInformation("Claimed order {OrderNumber} (#{OrderId}) for a scheduled {Plan} update",
                candidate.OrderNumber, candidate.Id, candidate.MaintenancePlan);
            return candidate.Id;
        }

        return null;
    }

    /// <summary>
    /// Run one claimed order's update: assemble the recipe, dispatch a Forge Update job (streaming logs
    /// into the coin's BuildLog), then branch on the classified outcome. The claim is always released at
    /// the end so a transient failure never strands the order. Never throws out of the loop.
    /// </summary>
    private async Task RunUpdateAsync(int orderId, CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var assembler = scope.ServiceProvider.GetRequiredService<RecipeAssembler>();
        var opts = options.CurrentValue;

        var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null)
        {
            return;
        }

        var request = order.CoinRequestId is { } rid
            ? await db.CoinRequests.FirstOrDefaultAsync(r => r.Id == rid, ct)
            : null;

        var now = DateTime.UtcNow;
        // The due slot we're servicing  -  advances are computed FROM this, not from "now", for clockwork.
        var dueSlot = order.NextUpdateDueUtc ?? now;

        try
        {
            if (request is null || string.IsNullOrWhiteSpace(request.RecipeJson))
            {
                RecordFailed(order, opts, now, "order has no coin request / recipe to update");
                return;
            }

            // Assemble the frozen-schema recipe (the dispatcher validates coincreators-recipe/v1).
            CoinRecipeForm form;
            try
            {
                form = JsonSerializer.Deserialize<CoinRecipeForm>(request.RecipeJson, RecipeFormJson) ?? new CoinRecipeForm();
            }
            catch (JsonException ex)
            {
                RecordFailed(order, opts, now, "stored recipe is not valid JSON: " + ex.Message);
                return;
            }

            var recipeJson = assembler.BuildJson(form);
            var baseId = form.CoinType.Base;
            var baseInfo = BaseCatalog.Find(baseId);
            var currentRef = baseInfo is { } bi
                ? (!string.IsNullOrWhiteSpace(bi.Commit) ? bi.Commit : bi.BaseVersion)
                : null;

            var jobId = BuildJobId(order, now);
            var coinId = $"order-{order.OrderNumber}";

            var log = new StringBuilder();
            log.AppendLine($"=== Scheduled {order.MaintenancePlan.CadenceLabel()} update of {order.OrderNumber} " +
                           $"'{request.Name}' ({request.Ticker})  -  {now:O} ===");
            log.AppendLine($"Base '{baseId}' current ref '{currentRef ?? "?"}', previous ref '{order.LastUpdateBaseRef ?? "?"}'.");

            var spec = new ForgeJobSpec
            {
                JobId = jobId,
                Verb = ForgeVerb.Update,
                RecipeJson = recipeJson,
                BaseId = baseId,
                BaseRef = currentRef,
                PreviousBaseRef = order.LastUpdateBaseRef,
                CoinId = coinId,
            };

            using var jobCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            jobCts.CancelAfter(TimeSpan.FromSeconds(Math.Max(60, opts.JobTimeoutSeconds)));

            Func<ForgeLogLine, Task> onLog = line =>
            {
                log.AppendLine($"[{line.Stream}] {line.Text}");
                return Task.CompletedTask;
            };

            var outcome = await dispatcher.DispatchAsync(agentId: null, spec, onLog, jobCts.Token);
            log.AppendLine($"Engine outcome: status={outcome.Status} exit={outcome.ExitCode} {outcome.Message}");

            await BranchOnOutcomeAsync(scope, db, order, request, form, outcome, currentRef, dueSlot, log, opts, now, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Shutdown: leave the claim for a later reclaim rather than half-recording.
            return;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Scheduled update of order {OrderId} threw", orderId);
            notifications.OpsError(SlackChannelKind.Forge, $"scheduled update of order {orderId} threw", ex);
            RecordFailed(order, opts, DateTime.UtcNow, "update threw: " + ex.Message);
        }
        finally
        {
            // Always release the claim and persist whatever we recorded.
            order.UpdateClaimedUtc = null;
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (Exception saveEx)
            {
                logger.LogError(saveEx, "Failed to persist scheduled-update result for order {OrderId}", orderId);
                notifications.OpsError(SlackChannelKind.Stack, $"persist scheduled-update result for order {orderId} failed", saveEx);
            }
        }
    }

    /// <summary>Map the classified engine status to the success / blocked / failed branch.</summary>
    private async Task BranchOnOutcomeAsync(
        IServiceScope scope, AppDbContext db, Order order, CoinRequest request, CoinRecipeForm form,
        ForgeJobOutcome outcome, string? currentRef, DateTime dueSlot, StringBuilder log,
        CoinUpdateOptions opts, DateTime now, CancellationToken ct)
    {
        var status = (outcome.Status ?? string.Empty).Trim().ToLowerInvariant();
        switch (status)
        {
            case "ok":
            case "updated":
            case "uptodate":
            case "up-to-date":
                // Re-derived cleanly (or nothing changed). Publish + advance one whole cadence.
                await PublishAsync(scope, request, form, outcome, log, ct);
                order.LastUpdateStatus = status == "uptodate" || status == "up-to-date" ? "uptodate" : "updated";
                order.LastUpdateUtc = now;
                order.LastUpdateBaseRef = currentRef ?? order.LastUpdateBaseRef;
                // Advance from the DUE SLOT (clockwork), skipping any slots already missed while down.
                order.NextUpdateDueUtc = NextAlignedSlot(order.MaintenancePlan, dueSlot, now);
                request.BuildLog = Append(request.BuildLog, log.ToString());
                logger.LogInformation("Order {OrderNumber} updated ({Status}); next due {Next:O}",
                    order.OrderNumber, order.LastUpdateStatus, order.NextUpdateDueUtc);
                notifications.EnqueueDiscord(request.Id, DiscordEvent.UpdateCompleted,
                    order.LastUpdateStatus == "uptodate"
                        ? $" **{request.Name}** ({request.Ticker}) checked for updates  -  already up to date."
                        : $" **{request.Name}** ({request.Ticker}) was updated against the latest upstream and republished.");
                break;

            case "blocked-on-upstream":
            case "blocked":
                // Upstream moved/removed an anchor  -  wait for upstream. Retry sooner; do NOT advance a
                // full cadence and never penalise.
                order.LastUpdateStatus = "blocked-on-upstream";
                order.LastUpdateUtc = now;
                order.NextUpdateDueUtc = now.AddDays(Math.Max(1, opts.BlockedRetryDays));
                request.BuildLog = Append(request.BuildLog, log.ToString());
                logger.LogWarning("Order {OrderNumber} blocked on upstream; retry {Next:O} (cadence not advanced)",
                    order.OrderNumber, order.NextUpdateDueUtc);
                notifications.OpsInfo(SlackChannelKind.Systems,
                    $":hourglass_flowing_sand: scheduled update req-{request.Id} ({request.Ticker}) blocked on upstream; retry {order.NextUpdateDueUtc:yyyy-MM-dd}.");
                break;

            default:
                // failed (incl. no agent / channel off / transport / validation). Short backoff; the
                // schedule is NOT advanced to a clean state  -  a failed update never burns a slot.
                RecordFailed(order, opts, now, outcome.Message ?? "update failed");
                request.BuildLog = Append(request.BuildLog, log.ToString());
                // Discord = user-facing: sanitize; #forge-errors keeps the raw reason.
                notifications.EnqueueDiscord(request.Id, DiscordEvent.UpdateFailed,
                    $" Scheduled update for **{request.Name}** ({request.Ticker}) failed: {UserMessage.Sanitize(outcome.Message)}. We'll retry automatically.");
                notifications.EnqueueSlack(SlackChannelKind.Forge,
                    $"[portal] scheduled update req-{request.Id} ({request.Ticker}) failed: {outcome.Message ?? "update failed"}", NotificationSeverity.Error);
                break;
        }
    }

    /// <summary>
    /// Publish on a successful update: re-derive the coin source locally (mirroring BuildWorker), append
    /// the engine's emitted patch as the changelog, and push the regenerated source + rebuilt wallets to
    /// the coin's repo via the existing <see cref="GitHubProvisioner"/>. Resilient: a publish hiccup is
    /// logged and never fails the update (the success/cadence advance still stands  -  the next run republishes).
    /// </summary>
    private async Task PublishAsync(
        IServiceScope scope, CoinRequest request, CoinRecipeForm form, ForgeJobOutcome outcome,
        StringBuilder log, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(outcome.Patch))
        {
            log.AppendLine("Changelog patch (emitted by the engine):");
            log.AppendLine(outcome.Patch);
        }

        var runner = scope.ServiceProvider.GetRequiredService<IGenerationRunner>();
        if (!runner.EngineAvailable)
        {
            log.AppendLine("Publish: local generation engine unavailable  -  recorded the engine patch as the changelog; " +
                           "the connected agent published the rebuilt artifacts.");
            return;
        }

        var baseTrees = scope.ServiceProvider.GetRequiredService<BaseTreeProvider>();
        var provisioner = scope.ServiceProvider.GetRequiredService<GitHubProvisioner>();
        var engineOpts = scope.ServiceProvider.GetRequiredService<IOptionsMonitor<BuildEngineOptions>>().CurrentValue;

        var assembler = scope.ServiceProvider.GetRequiredService<RecipeAssembler>();
        var recipeJson = assembler.BuildJson(form);

        var basePath = await baseTrees.EnsureBaseTreeAsync(form.CoinType.Base, log, ct);
        if (basePath is null)
        {
            log.AppendLine($"Publish: base tree '{form.CoinType.Base}' unavailable  -  skipped local republish (patch recorded).");
            return;
        }

        var workTree = Path.Combine(engineOpts.WorkDir, $"update-{request.Id}-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(workTree);
            var gen = runner.Generate(recipeJson, basePath, workTree);
            log.Append(gen.Log);
            if (!gen.Success || gen.OutputDirectory is null)
            {
                log.AppendLine("Publish: re-derive for republish failed  -  patch recorded; repo not updated this run.");
                return;
            }

            var repoName = ResolveRepoName(request);
            var customerUser = GitHubProvisionStep.ResolveCustomerGitHubUser(request, null);
            var result = await provisioner.ProvisionAsync(repoName, gen.OutputDirectory, customerUser, log, ct);
            if (result.RepoUrl is not null)
            {
                log.AppendLine($"Publish: pushed regenerated source + changelog to {result.RepoUrl}.");
            }
        }
        finally
        {
            TryDelete(workTree);
        }
    }

    /// <summary>
    /// Reclaim crashed claims: an <see cref="Order.UpdateClaimedUtc"/> older than the claim timeout is a
    /// run that died mid-flight; clear it so a later scan can pick the order up again.
    /// </summary>
    private async Task ReclaimStaleClaimsAsync(CancellationToken ct)
    {
        var opts = options.CurrentValue;
        var cutoff = DateTime.UtcNow.AddMinutes(-Math.Max(1, opts.ClaimTimeoutMinutes));

        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var stale = await db.Orders
            .Where(o => o.UpdateClaimedUtc != null && o.UpdateClaimedUtc < cutoff)
            .ToListAsync(ct);

        if (stale.Count == 0)
        {
            return;
        }

        foreach (var o in stale)
        {
            o.UpdateClaimedUtc = null;
            logger.LogWarning("Reclaimed stale update claim on order {OrderNumber} (claimed {Claimed:O})",
                o.OrderNumber, cutoff);
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Record a failed update: status + short backoff retry; never advance to a clean state.</summary>
    private static void RecordFailed(Order order, CoinUpdateOptions opts, DateTime now, string message)
    {
        order.LastUpdateStatus = "failed";
        order.LastUpdateUtc = now;
        // Short backoff; the due slot is intentionally NOT advanced past one retry window  -  a failed
        // update must never silently consume a cadence slot.
        order.NextUpdateDueUtc = now.AddHours(Math.Max(1, opts.FailedRetryHours));
        _ = message;
    }

    /// <summary>
    /// The next clockwork slot strictly after <paramref name="now"/>, stepping one cadence at a time from
    /// the slot just serviced. If the worker was down for several periods this skips the missed slots
    /// (no backlog burst) while staying aligned to the original time-of-day.
    /// </summary>
    private static DateTime NextAlignedSlot(MaintenancePlan plan, DateTime servicedSlot, DateTime now)
    {
        var next = plan.AddCadence(servicedSlot);
        // Guard against pathological config (plan with no cadence)  -  AddCadence returns the same value.
        var guard = 0;
        while (next <= now && guard++ < 4000)
        {
            var advanced = plan.AddCadence(next);
            if (advanced <= next)
            {
                break; // no forward progress (None)  -  avoid an infinite loop
            }
            next = advanced;
        }
        return next;
    }

    /// <summary>A filesystem-safe job id, e.g. <c>update-CG-2026-0007-202606101430</c>.</summary>
    private static string BuildJobId(Order order, DateTime now)
    {
        var sb = new StringBuilder("update-");
        foreach (var c in order.OrderNumber)
        {
            sb.Append(char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-');
        }
        sb.Append('-').Append(now.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture));
        return sb.ToString();
    }

    /// <summary>
    /// The repo name to publish into: reuse the recorded <see cref="CoinRequest.RepoUrl"/> tail when the
    /// coin already has a provisioned repo, else fall back to a deterministic name from the request.
    /// </summary>
    private static string ResolveRepoName(CoinRequest request)
    {
        if (!string.IsNullOrWhiteSpace(request.RepoUrl))
        {
            var tail = request.RepoUrl!.TrimEnd('/');
            var slash = tail.LastIndexOf('/');
            if (slash >= 0 && slash < tail.Length - 1)
            {
                return tail[(slash + 1)..];
            }
        }
        return GitHubProvisionStep.BuildRepoName($"REQ-{request.Id}", request.Name, request.Id);
    }

    private static string Append(string? existing, string addition)
    {
        var combined = string.IsNullOrEmpty(existing) ? addition : existing + "\n" + addition;
        const int max = 200_000;
        return combined.Length <= max ? combined : combined[^max..];
    }

    private void TryDelete(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not delete update work tree {Dir}", dir);
        }
    }
}
