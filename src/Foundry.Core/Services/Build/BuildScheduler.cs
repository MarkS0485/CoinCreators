using System.Text;
using System.Text.Json;
using Foundry.Core.Data;
using Foundry.Core.Models;
using Foundry.Core.Models.Build;
using Foundry.Core.Models.Recipe;
using Foundry.Core.Services.Forge;
using Foundry.Core.Services.Notifications;
using Foundry.Core.Services.Recipe;
using Foundry.Core.Services.Slack;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Services.Build;

/// <summary>
/// The ADDITIVE work scheduler that orchestrates coin builds across the in-app library (the Internal box,
/// capacity fixed 1) and remote Forge agents (capacity sized by hardware). The website is the orchestrator.
///
/// SAFETY: this layer only ASSIGNS work; it never performs the <c>Queued→Building</c> transition for an
/// internal build — the existing <see cref="BuildWorker"/> remains the single owner of executing internal
/// builds. With zero remote servers and/or no <c>FORGE_LIB</c>, every Queued request is assigned to the
/// Internal box (or left unassigned, which the BuildWorker still claims), so the legacy single-build path
/// is preserved exactly.
///
/// Each cycle:
/// <list type="number">
/// <item>read enabled servers and their concrete capacity;</item>
/// <item>for the oldest Queued+unassigned requests (priority-first, reusing the existing index ordering),
/// pick an enabled server with a free slot whose verb/base allow-lists permit the job, and ASSIGN it with
/// a guarded compare-and-set on <see cref="RemoteServer.InFlight"/> (so two cycles can't oversubscribe);</item>
/// <item>under <c>FORGE_LIB</c>, dispatch Remote assignments to the agent and decrement InFlight when the
/// agent reports terminal; Internal assignments are left for the BuildWorker, which decrements on terminal;</item>
/// <item>reconcile each server's InFlight from the actual non-terminal Building requests, healing drift.</item>
/// </list>
/// </summary>
public sealed class BuildScheduler(
    IServiceScopeFactory scopeFactory,
    IOptionsMonitor<BuildEngineOptions> engineOptions,
#if FORGE_LIB
    IForgeDispatcher dispatcher,
#endif
    NotificationDispatcher notifications,
    ILogger<BuildScheduler> logger) : BackgroundService
{
    private static readonly JsonSerializerOptions RecipeFormJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private DateTime _lastReconcileUtc = DateTime.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var poll = TimeSpan.FromSeconds(Math.Max(1, engineOptions.CurrentValue.PollIntervalSeconds));
        using var timer = new PeriodicTimer(poll);

        logger.LogInformation(
            "BuildScheduler started: poll {Poll}s. Assigns Queued builds across the in-app library + remote agents " +
            "(additive layer; BuildWorker still owns internal execution).", poll.TotalSeconds);

        do
        {
            try
            {
                await ReconcileAsync(stoppingToken);
                await RunCycleAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "BuildScheduler cycle failed");
                notifications.EnqueueSlack(SlackChannelKind.Systems, $"BuildScheduler cycle failed: {ex.Message}", NotificationSeverity.Error);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Assign as many oldest-first Queued+unassigned requests to free server slots as fit this cycle.</summary>
    private async Task RunCycleAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var servers = scope.ServiceProvider.GetRequiredService<RemoteServerService>();

        // Enabled servers only. Internal is always considered; Remote rows are only usable under FORGE_LIB
        // (see ConcreteCapacity below — remote capacity is forced to 0 without the channel).
        var enabled = await db.RemoteServers
            .Where(s => s.Enabled)
            .ToListAsync(ct);
        if (enabled.Count == 0)
        {
            return;
        }

        // The capacity we'll guard the compare-and-set against, computed in C# (the computed property
        // can't be translated to SQL). A Draining server takes no NEW assignments.
        var capacities = enabled.ToDictionary(s => s.Id, ConcreteCapacity);

        // Total free slots across all enabled servers bounds how many we try to assign this cycle.
        var totalFree = enabled.Sum(s => Math.Max(0, capacities[s.Id] - s.InFlight));
        if (totalFree <= 0)
        {
            return;
        }

        // Priority (reseller/API) builds first, then oldest — same ordering as the BuildWorker claim,
        // backed by the existing (Status, IsPriority, CreatedUtc) index.
        var candidates = await db.CoinRequests
            .Where(r => r.Status == CoinRequestStatus.Queued && r.AssignedServerId == null)
            .OrderByDescending(r => r.IsPriority)
            .ThenBy(r => r.CreatedUtc)
            .Take(totalFree)
            .ToListAsync(ct);

        if (candidates.Count == 0)
        {
            return;
        }

        foreach (var request in candidates)
        {
            var baseId = TryGetBaseId(request);

            // Find an enabled, non-draining server with a free slot that permits this job, internal first
            // (preserve the legacy in-app path), then remote boxes ordered by most free capacity.
            var ordered = enabled
                .Where(s => s.Status != RemoteServerStatus.Draining)
                .Where(s => Math.Max(0, capacities[s.Id] - s.InFlight) > 0)
                .Where(s => Permits(s, baseId))
                .OrderByDescending(s => s.Kind == RemoteServerKind.Internal)
                .ThenByDescending(s => capacities[s.Id] - s.InFlight);

            foreach (var server in ordered)
            {
                // Guarded compare-and-set: claims the slot ONLY while InFlight < capacity.
                var claimed = await servers.TryIncrementInFlightAsync(server.Id, capacities[server.Id], ct);
                if (!claimed)
                {
                    continue; // another cycle took the last slot; try the next server
                }

                // Reflect the claim in our in-memory snapshot so the same server can be re-picked this cycle.
                server.InFlight += 1;

                // Record the assignment on the request. NOTE: we DO NOT touch Status here — the
                // Queued→Building transition is owned by the executor (BuildWorker for Internal, the agent
                // dispatch path for Remote). This keeps exactly one component performing that transition.
                var kind = server.Kind == RemoteServerKind.Internal ? "Internal" : "Remote";
                var assigned = await db.CoinRequests
                    .Where(r => r.Id == request.Id
                                && r.Status == CoinRequestStatus.Queued
                                && r.AssignedServerId == null)
                    .ExecuteUpdateAsync(r => r
                        .SetProperty(x => x.AssignedServerId, server.Id)
                        .SetProperty(x => x.AssignmentKind, kind), ct);

                if (assigned == 0)
                {
                    // Lost the race: the executor (BuildWorker) already flipped this request to Building,
                    // or another cycle assigned it. Roll the slot back so InFlight doesn't leak, and stop
                    // trying to place THIS request (it's no longer Queued+unassigned).
                    await servers.DecrementInFlightAsync(server.Id, ct);
                    server.InFlight -= 1;
                    break;
                }

                logger.LogInformation("Assigned request {RequestId} to server {Server} (#{ServerId}, {Kind})",
                    request.Id, server.Name, server.Id, kind);

#if FORGE_LIB
                if (server.Kind == RemoteServerKind.Remote)
                {
                    await DispatchRemoteAsync(scope, request.Id, server, baseId, ct);
                }
#endif
                break; // assigned — move to the next request
            }
        }
    }

    /// <summary>
    /// The concrete capacity used to guard assignment. Internal is always 1. Remote capacity is the
    /// hardware-sized value ONLY when the command channel is compiled in — without <c>FORGE_LIB</c> a
    /// Remote box can never run anything, so it is forced to 0 (internal-only behaviour is unaffected).
    /// </summary>
    private static int ConcreteCapacity(RemoteServer s)
    {
        if (s.Kind == RemoteServerKind.Internal)
        {
            return 1;
        }
#if FORGE_LIB
        return s.Capacity;
#else
        return 0;
#endif
    }

    /// <summary>
    /// True when the server's verb/base allow-lists permit a Build job for <paramref name="baseId"/>.
    /// The Internal row permits all verbs/bases unless explicitly configured. Remote rows require Build in
    /// their verb list and the base in their base list (or a <c>*</c> wildcard).
    /// </summary>
    private static bool Permits(RemoteServer server, string? baseId)
    {
        if (server.Kind == RemoteServerKind.Internal)
        {
            // Internal permits everything unless an operator has narrowed it.
            return PermitsVerb(server.AllowedVerbsCsv, "Build", emptyMeansAll: true)
                && PermitsBase(server.AllowedBasesCsv, baseId, emptyMeansAll: true);
        }

        return PermitsVerb(server.AllowedVerbsCsv, "Build", emptyMeansAll: false)
            && PermitsBase(server.AllowedBasesCsv, baseId, emptyMeansAll: false);
    }

    private static bool PermitsVerb(string csv, string verb, bool emptyMeansAll)
    {
        var items = Split(csv);
        if (items.Count == 0)
        {
            return emptyMeansAll;
        }
        return items.Any(v => string.Equals(v, verb, StringComparison.OrdinalIgnoreCase));
    }

    private static bool PermitsBase(string csv, string? baseId, bool emptyMeansAll)
    {
        var items = Split(csv);
        if (items.Count == 0)
        {
            return emptyMeansAll;
        }
        if (items.Any(b => b == "*"))
        {
            return true;
        }
        // No base on the request (couldn't parse) — only an "all" list can accept it.
        return baseId is not null
            && items.Any(b => string.Equals(b, baseId, StringComparison.OrdinalIgnoreCase));
    }

    private static List<string> Split(string? csv)
        => string.IsNullOrWhiteSpace(csv)
            ? []
            : csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    /// <summary>Best-effort extraction of the recipe base id from the request's stored recipe JSON.</summary>
    private static string? TryGetBaseId(CoinRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.RecipeJson))
        {
            return null;
        }
        try
        {
            var form = JsonSerializer.Deserialize<CoinRecipeForm>(request.RecipeJson, RecipeFormJson);
            var b = form?.CoinType.Base;
            return string.IsNullOrWhiteSpace(b) ? null : b;
        }
        catch (JsonException)
        {
            return null;
        }
    }

#if FORGE_LIB
    /// <summary>
    /// Dispatch a Remote-assigned request to the Forge agent, then perform the Queued→Building transition
    /// (the Remote executor owns it), stream logs into the request, branch on the terminal outcome, and
    /// ALWAYS decrement the server's InFlight when the agent reports terminal. Resilient: never throws.
    /// </summary>
    private async Task DispatchRemoteAsync(
        IServiceScope scope, int requestId, RemoteServer server, string? baseId, CancellationToken ct)
    {
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var servers = scope.ServiceProvider.GetRequiredService<RemoteServerService>();
        var assembler = scope.ServiceProvider.GetRequiredService<RecipeAssembler>();

        var request = await db.CoinRequests.FirstOrDefaultAsync(r => r.Id == requestId, ct);
        if (request is null)
        {
            await servers.DecrementInFlightAsync(server.Id, ct);
            return;
        }

        var log = new StringBuilder();
        try
        {
            if (string.IsNullOrWhiteSpace(request.RecipeJson))
            {
                throw new InvalidOperationException("request has no stored recipe (RecipeJson is empty)");
            }

            var form = JsonSerializer.Deserialize<CoinRecipeForm>(request.RecipeJson, RecipeFormJson)
                       ?? new CoinRecipeForm();
            var recipeJson = assembler.BuildJson(form);

            // Remote execution owns the Queued→Building transition for this request (guarded so a racing
            // BuildWorker claim can't double-build): only flip if it's still Queued and assigned to us.
            var moved = await db.CoinRequests
                .Where(r => r.Id == request.Id
                            && r.Status == CoinRequestStatus.Queued
                            && r.AssignedServerId == server.Id)
                .ExecuteUpdateAsync(r => r
                    .SetProperty(x => x.Status, CoinRequestStatus.Building)
                    .SetProperty(x => x.BuildStartedUtc, DateTime.UtcNow)
                    .SetProperty(x => x.BuildFinishedUtc, (DateTime?)null)
                    .SetProperty(x => x.LastBuildError, (string?)null)
                    .SetProperty(x => x.BuildAttempts, x => x.BuildAttempts + 1), ct);
            if (moved == 0)
            {
                // Someone else already moved it — release our slot and bail.
                await servers.DecrementInFlightAsync(server.Id, ct);
                return;
            }

            log.AppendLine($"=== Remote build of request {request.Id} '{request.Name}' ({request.Ticker}) " +
                           $"on '{server.Name}' — {DateTime.UtcNow:O} ===");

            notifications.EnqueueDiscord(request.Id, DiscordEvent.BuildStarted,
                $"🔨 Build started for **{request.Name}** ({request.Ticker}) on `{server.Name}`…");

            var spec = new ForgeJobSpec
            {
                JobId = $"build-{request.Id}-{Guid.NewGuid():N}",
                Verb = ForgeVerb.Build,
                RecipeJson = recipeJson,
                BaseId = baseId,
                CoinId = $"req-{request.Id}",
            };

            using var jobCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            jobCts.CancelAfter(TimeSpan.FromHours(6));

            Func<ForgeLogLine, Task> onLog = line =>
            {
                log.AppendLine($"[{line.Stream}] {line.Text}");
                return Task.CompletedTask;
            };

            var outcome = await dispatcher.DispatchAsync(server.AgentId, spec, onLog, jobCts.Token);
            log.AppendLine($"Agent outcome: status={outcome.Status} exit={outcome.ExitCode} {outcome.Message}");

            var success = string.Equals(outcome.Status, "ok", StringComparison.OrdinalIgnoreCase)
                          || string.Equals(outcome.Status, "ready", StringComparison.OrdinalIgnoreCase)
                          || string.Equals(outcome.Status, "updated", StringComparison.OrdinalIgnoreCase);

            await db.CoinRequests
                .Where(r => r.Id == request.Id)
                .ExecuteUpdateAsync(r => r
                    .SetProperty(x => x.Status, success ? CoinRequestStatus.Ready : CoinRequestStatus.Failed)
                    .SetProperty(x => x.BuildFinishedUtc, DateTime.UtcNow)
                    .SetProperty(x => x.LastBuildError, success ? null : (outcome.Message ?? "remote build failed"))
                    .SetProperty(x => x.BuildLog, Truncate(log.ToString())), ct);

            if (success)
            {
                notifications.EnqueueDiscord(request.Id, DiscordEvent.BuildSucceeded,
                    $"✅ **{request.Name}** ({request.Ticker}) built successfully on `{server.Name}` — your download is ready.");
            }
            else
            {
                var why = outcome.Message ?? "remote build failed";
                // Discord = user-facing: sanitize the agent-supplied reason; #forge-errors keeps it raw.
                notifications.EnqueueDiscord(request.Id, DiscordEvent.BuildFailed,
                    $"❌ Build of **{request.Name}** ({request.Ticker}) failed: {UserMessage.Sanitize(why)}");
                // Forward the forge failure we received over the channel to the ops Forge Slack channel.
                notifications.EnqueueSlack(SlackChannelKind.Forge,
                    $"[portal] forge build req-{request.Id} ({request.Ticker}) on {server.Name} failed: {why}", NotificationSeverity.Error);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Host shutdown: leave the request Building for the BuildWorker's reclaim path to recover.
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Remote dispatch of request {RequestId} threw", requestId);
            log.AppendLine("EXCEPTION: " + ex.Message);
            try
            {
                await db.CoinRequests
                    .Where(r => r.Id == requestId)
                    .ExecuteUpdateAsync(r => r
                        .SetProperty(x => x.Status, CoinRequestStatus.Failed)
                        .SetProperty(x => x.BuildFinishedUtc, DateTime.UtcNow)
                        .SetProperty(x => x.LastBuildError, ex.Message)
                        .SetProperty(x => x.BuildLog, Truncate(log.ToString())), ct);
            }
            catch (Exception saveEx)
            {
                logger.LogError(saveEx, "Failed to persist remote-build failure for request {RequestId}", requestId);
                notifications.OpsError(SlackChannelKind.Stack, $"persist remote-build failure for req-{requestId} failed", saveEx);
            }

            notifications.EnqueueDiscord(request.Id, DiscordEvent.BuildFailed,
                $"❌ Build of **{request.Name}** ({request.Ticker}) failed: {UserMessage.Sanitize(ex.Message)}");
            notifications.EnqueueSlack(SlackChannelKind.Forge,
                $"[portal] forge dispatch req-{requestId} on {server.Name} threw: {ex.Message}", NotificationSeverity.Error);
        }
        finally
        {
            // The agent has reported terminal (or we failed/cancelled) — release the slot.
            await servers.DecrementInFlightAsync(server.Id, CancellationToken.None);
        }
    }

    private static string Truncate(string s, int max = 60_000)
        => s.Length <= max ? s : s[..max] + "\n…(truncated)";
#endif

    /// <summary>
    /// Reconciler: periodically recompute each server's <see cref="RemoteServer.InFlight"/> from the
    /// CoinRequests currently in a non-terminal Building state assigned to it, healing drift after a crash
    /// (e.g. a request reclaimed back to Queued, or terminated without the decrement landing).
    /// </summary>
    private async Task ReconcileAsync(CancellationToken ct)
    {
        // Run at most once a minute — it's a self-healing sweep, not a hot path.
        if (DateTime.UtcNow - _lastReconcileUtc < TimeSpan.FromMinutes(1))
        {
            return;
        }
        _lastReconcileUtc = DateTime.UtcNow;

        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var servers = scope.ServiceProvider.GetRequiredService<RemoteServerService>();

        var all = await db.RemoteServers.Select(s => new { s.Id, s.InFlight }).ToListAsync(ct);
        if (all.Count == 0)
        {
            return;
        }

        // Actual in-flight (reserved-or-running) builds per assigned server: a slot is held from the
        // moment of assignment (still Queued) through execution (Building), and released at terminal.
        // Counting only Building would drop a reservation that hasn't been picked up yet, so include
        // Queued assignments too — but exclude internal slots already released by the BuildWorker
        // ("Internal-done"), which are terminal but may briefly retain AssignedServerId.
        var actual = await db.CoinRequests
            .Where(r => (r.Status == CoinRequestStatus.Queued || r.Status == CoinRequestStatus.Building)
                        && r.AssignedServerId != null
                        && r.AssignmentKind != "Internal-done")
            .GroupBy(r => r.AssignedServerId!.Value)
            .Select(g => new { ServerId = g.Key, Count = g.Count() })
            .ToListAsync(ct);
        var actualById = actual.ToDictionary(a => a.ServerId, a => a.Count);

        foreach (var s in all)
        {
            var truth = actualById.GetValueOrDefault(s.Id, 0);
            if (truth != s.InFlight)
            {
                logger.LogWarning("Reconciling server #{ServerId} InFlight {Was} → {Now}", s.Id, s.InFlight, truth);
                await servers.SetInFlightAsync(s.Id, truth, ct);
            }
        }
    }
}
