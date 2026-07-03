using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Foundry.Core.Data;
using Foundry.Core.Models;
using Foundry.Core.Models.Build;
using Foundry.Core.Models.Recipe;
using Foundry.Core.Services;
using Foundry.Core.Services.Forge;
using Foundry.Core.Services.Github;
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
/// SAFETY: this layer only ASSIGNS work; it never performs the <c>Queued->Building</c> transition for an
/// internal build  -  the existing <see cref="BuildWorker"/> remains the single owner of executing internal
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
    IBuildHandoff handoff,
#endif
    NotificationDispatcher notifications,
    ILogger<BuildScheduler> logger) : BackgroundService
{
    private static readonly JsonSerializerOptions RecipeFormJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private DateTime _lastReconcileUtc = DateTime.MinValue;

#if FORGE_LIB
    /// <summary>In-flight remote dispatches, tracked so a build's (minutes->hours) runtime never blocks the
    /// assignment loop and so shutdown can drain them. See <see cref="LaunchRemoteDispatch"/>.</summary>
    private readonly ConcurrentDictionary<Task, byte> _dispatches = new();
#endif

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

#if FORGE_LIB
    /// <summary>
    /// On host shutdown, give in-flight remote dispatches a brief window to finish so a build isn't
    /// abandoned mid-flight (otherwise it's only recovered later by the stuck-build reclaim). Bounded by
    /// the shutdown token; best-effort and never throws.
    /// </summary>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);

        var inflight = _dispatches.Keys.ToArray();
        if (inflight.Length == 0)
        {
            return;
        }

        logger.LogInformation("BuildScheduler draining {Count} in-flight remote dispatch(es) on shutdown...", inflight.Length);
        try
        {
            // Each dispatch owns its scope and already swallows its own faults, so WhenAll won't throw;
            // WaitAsync just bounds the drain to the host's shutdown deadline.
            await Task.WhenAll(inflight).WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            logger.LogWarning("Shutdown deadline hit with remote dispatches still running; they'll be recovered by stuck-build reclaim.");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Draining remote dispatches on shutdown faulted (non-fatal).");
        }
    }
#endif

    /// <summary>Assign as many oldest-first Queued+unassigned requests to free server slots as fit this cycle.</summary>
    private async Task RunCycleAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var servers = scope.ServiceProvider.GetRequiredService<RemoteServerService>();

        // Enabled servers only. Internal is always considered; Remote rows are only usable under FORGE_LIB
        // (see ConcreteCapacity below  -  remote capacity is forced to 0 without the channel).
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

        // Priority (reseller/API) builds first, then oldest  -  same ordering as the BuildWorker claim,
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

                // Record the assignment on the request. NOTE: we DO NOT touch Status here  -  the
                // Queued->Building transition is owned by the executor (BuildWorker for Internal, the agent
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
                    // Launch the remote build WITHOUT awaiting it here. DispatchAsync blocks for the entire
                    // compile (minutes->hours); awaiting it inside this loop single-threaded ALL dispatch, so
                    // only one build ever ran farm-wide and a second agent (or a second slot on the same
                    // agent) never received work. Run it on its own task + fresh scope and track it so
                    // shutdown can drain. The InFlight slot was already claimed above and DispatchRemoteAsync
                    // always releases it on every terminal path, so capacity accounting stays correct.
                    LaunchRemoteDispatch(request.Id, server, baseId, ct);
                }
#endif
                break; // assigned  -  move to the next request
            }
        }
    }

    /// <summary>
    /// The concrete capacity used to guard assignment. Internal is always 1. Remote capacity is the
    /// hardware-sized value ONLY when the command channel is compiled in  -  without <c>FORGE_LIB</c> a
    /// Remote box can never run anything, so it is forced to 0 (internal-only behaviour is unaffected).
    /// IMPORTANT: this reads the CONFIGURED per-slot sizing (<c>BuildEngine:CoresPerSlot</c> /
    /// <c>:RamGbPerSlot</c>)  -  NOT the 8c/8GB default baked into <see cref="RemoteServer.Capacity"/>. The
    /// default divisor silently floored a deliberately small-cored agent (e.g. an agent reporting Cores=3 to
    /// cap its own job-slots) to capacity 0, so the scheduler dispatched nothing. With CoresPerSlot=1 an
    /// agent's reported Cores IS its slot count, which is what the operator intends when sizing a box.
    /// </summary>
    private int ConcreteCapacity(RemoteServer s)
    {
        if (s.Kind == RemoteServerKind.Internal)
        {
            return 1;
        }
#if FORGE_LIB
        var opts = engineOptions.CurrentValue;
        return RemoteServer.CapacityFor(s, opts.CoresPerSlot, opts.RamGbPerSlot);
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
        // No base on the request (couldn't parse)  -  only an "all" list can accept it.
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
    /// Dispatch a Remote-assigned request to the Forge agent, then perform the Queued->Building transition
    /// (the Remote executor owns it), stream logs into the request, branch on the terminal outcome, and
    /// ALWAYS decrement the server's InFlight when the agent reports terminal. Resilient: never throws.
    /// </summary>
    /// <summary>
    /// Fire-and-forget a remote build on its OWN scope + task so the assignment loop is never blocked by the
    /// build's full runtime (this cycle's shared scope is disposed the moment <see cref="RunCycleAsync"/>
    /// returns, so the dispatch must own a fresh one). Tracked in <see cref="_dispatches"/> for
    /// drain-on-shutdown; faults are logged, never thrown  -  <see cref="DispatchRemoteAsync"/> already
    /// releases the InFlight slot on every terminal path.
    /// </summary>
    private void LaunchRemoteDispatch(int requestId, RemoteServer server, string? baseId, CancellationToken ct)
    {
        var task = Task.Run(async () =>
        {
            using var dispatchScope = scopeFactory.CreateScope();
            try
            {
                await DispatchRemoteAsync(dispatchScope, requestId, server, baseId, ct);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Background remote dispatch for request {RequestId} faulted", requestId);
            }
        }, CancellationToken.None);

        _dispatches[task] = 0;
        _ = task.ContinueWith(t => _dispatches.TryRemove(t, out _),
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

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

            // Remote execution owns the Queued->Building transition for this request (guarded so a racing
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
                // Someone else already moved it  -  release our slot and bail.
                await servers.DecrementInFlightAsync(server.Id, ct);
                return;
            }

            log.AppendLine($"=== Remote build of request {request.Id} '{request.Name}' ({request.Ticker}) " +
                           $"on '{server.Name}'  -  {DateTime.UtcNow:O} ===");

            notifications.EnqueueDiscord(request.Id, DiscordEvent.BuildStarted,
                $" Build started for **{request.Name}** ({request.Ticker}) on `{server.Name}`...");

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

            // Live-stream the agent's log to CoinRequest.BuildLog so the UI shows progress during the
            // (long) remote compile instead of nothing until terminal. The agent streams line-by-line and
            // frames can arrive CONCURRENTLY, so: (1) serialize the StringBuilder append under a lock (it's
            // not thread-safe); (2) guard the flush atomically (a plain bool raced, so flushes overlapped);
            // (3) flush via a SEPARATE DbContext from a fresh scope  -  sharing this dispatch's `db` threw
            // "second operation on this context" under concurrency, which (logged only at Debug) silently
            // killed every live flush, so the log appeared only at the end. Debounced to ~4s.
            var logLock = new object();
            var lastFlushUtc = DateTime.MinValue;
            var flushGate = 0;
            Func<ForgeLogLine, Task> onLog = async line =>
            {
                lock (logLock) { log.AppendLine($"[{line.Stream}] {line.Text}"); }

                if (DateTime.UtcNow - lastFlushUtc < TimeSpan.FromSeconds(4)) return;
                if (Interlocked.Exchange(ref flushGate, 1) == 1) return; // a flush is already running
                try
                {
                    lastFlushUtc = DateTime.UtcNow;
                    string snapshot;
                    lock (logLock) { snapshot = log.ToString(); }
                    using var flushScope = scopeFactory.CreateScope();
                    var flushDb = flushScope.ServiceProvider.GetRequiredService<AppDbContext>();
                    await flushDb.CoinRequests
                        .Where(r => r.Id == request.Id)
                        .ExecuteUpdateAsync(r => r
                            .SetProperty(x => x.BuildLog, Truncate(snapshot)), ct);
                }
                catch (Exception flushEx)
                {
                    // Best-effort: a live-log flush must never break the build dispatch (but surface it).
                    logger.LogWarning(flushEx, "Live BuildLog flush for request {RequestId} failed", request.Id);
                }
                finally
                {
                    Interlocked.Exchange(ref flushGate, 0);
                }
            };

            var outcome = await dispatcher.DispatchAsync(server.AgentId, spec, onLog, jobCts.Token);
            log.AppendLine($"Agent outcome: status={outcome.Status} exit={outcome.ExitCode} {outcome.Message}");

            // TRANSIENT "no agent could take it right now" (agents reconnecting after a restart, or the queue
            // briefly outran free slots): this is NOT a build failure. Release the claim back to Queued so the
            // next scheduler tick re-dispatches it once capacity returns. Failing it here is exactly what made
            // a 200-deep queue collapse into hundreds of "no connected agent permitted" Failed rows.
            if (outcome.IsUnavailable)
            {
                log.AppendLine("No agent available right now  -  returning request to the queue (will retry).");
                await db.CoinRequests
                    .Where(r => r.Id == request.Id)
                    .ExecuteUpdateAsync(r => r
                        .SetProperty(x => x.Status, CoinRequestStatus.Queued)
                        .SetProperty(x => x.AssignedServerId, (int?)null)
                        .SetProperty(x => x.AssignmentKind, (string?)null), ct);
                return;
            }

            var success = string.Equals(outcome.Status, "ok", StringComparison.OrdinalIgnoreCase)
                          || string.Equals(outcome.Status, "ready", StringComparison.OrdinalIgnoreCase)
                          || string.Equals(outcome.Status, "updated", StringComparison.OrdinalIgnoreCase);

            // The agent built the coin on ITS OWN disk, so the portal-side GitHubProvisionStep (an
            // IPostBuildStep that only runs for internal BuildWorker builds) never fired. Provision the
            // customer's repo here for a successful remote build by re-deriving the source locally
            // (deterministic from the same recipe + base) and pushing it via the shared provisioner.
            if (success)
            {
                // MANDATORY CORE FIRST: harvest the agent's compiled wallet packages into the portal's
                // BuildOutput so they surface as website downloads on EVERY successful build. This must
                // happen BEFORE  -  and independently of  -  the optional GitHub plugin below: a plugin
                // failure must never replace or block the core downloads.
                await HarvestRemoteArtifactsAsync(scope, request, spec.JobId, log, ct);

                // OPTIONAL ADDON: provision the customer's GitHub repo (best-effort, never blocks).
                await ProvisionGitHubRepoAsync(scope, request, form, log, ct);
            }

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
                    $" **{request.Name}** ({request.Ticker}) built successfully on `{server.Name}`  -  your download is ready.");
            }
            else
            {
                var why = outcome.Message ?? "remote build failed";
                // Discord = user-facing: sanitize the agent-supplied reason; #forge-errors keeps it raw.
                notifications.EnqueueDiscord(request.Id, DiscordEvent.BuildFailed,
                    $" Build of **{request.Name}** ({request.Ticker}) failed: {UserMessage.Sanitize(why)}");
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
                $" Build of **{request.Name}** ({request.Ticker}) failed: {UserMessage.Sanitize(ex.Message)}");
            notifications.EnqueueSlack(SlackChannelKind.Forge,
                $"[portal] forge dispatch req-{requestId} on {server.Name} threw: {ex.Message}", NotificationSeverity.Error);
        }
        finally
        {
            // The agent has reported terminal (or we failed/cancelled)  -  release the slot.
            await servers.DecrementInFlightAsync(server.Id, CancellationToken.None);
        }
    }

    /// <summary>
    /// MANDATORY CORE for a SUCCESSFUL REMOTE build: harvest the agent's pre-zipped wallet packages into
    /// the portal's BuildOutput so they surface as website downloads. A remote agent compiles on ITS OWN
    /// disk and (unlike the in-app <c>CompileStep</c>) the portal never records <c>BuildArtifact</c> rows,
    /// so an agent build got a GitHub repo but NO downloads. The agent runs on loopback (same box) and
    /// leaves finished packages under <c>{AgentWorkDir}/{jobId}/_artifacts/</c> (e.g. <c>*-linux-x64.tar.gz</c>,
    /// <c>*-windows-x64.zip</c>, <c>*-src.zip</c>). We copy each into <c>{BuildOutput}/{requestId}/</c> and
    /// record a <see cref="BuildArtifact"/> row per file, MIRRORING <see cref="CompileStep"/>.
    ///
    /// RESILIENT + IDEMPOTENT: skips files already recorded for this request (a retry never double-inserts),
    /// degrades to a clear-logged no-op when <c>AgentWorkDir</c> is unset or the dir is missing, and NEVER
    /// throws out of the dispatch loop (a harvest fault is logged loudly  -  it IS the core  -  but cannot crash
    /// the build). Paid downloads never expire; Demo packages inherit the 90-day window.
    /// </summary>
    private async Task HarvestRemoteArtifactsAsync(
        IServiceScope scope, CoinRequest request, string jobId, StringBuilder log, CancellationToken ct)
    {
        try
        {
            var agentWorkDir = engineOptions.CurrentValue.AgentWorkDir;
            if (string.IsNullOrWhiteSpace(agentWorkDir))
            {
                log.AppendLine("Harvest: BuildEngine:AgentWorkDir is unset  -  no downloads recorded " +
                               "(set it to the agent's WORKDIR, e.g. /home/ubuntu/forge/work, on the box).");
                logger.LogWarning("Harvest skipped for request {RequestId}: AgentWorkDir unset", request.Id);
                return;
            }

            var artifactsDir = Path.Combine(agentWorkDir, jobId, "_artifacts");
            if (!Directory.Exists(artifactsDir))
            {
                log.AppendLine($"Harvest: agent artifacts dir not found at {artifactsDir}  -  no downloads recorded.");
                logger.LogWarning("Harvest: agent artifacts dir not found at {Dir} for request {RequestId}",
                    artifactsDir, request.Id);
                return;
            }

            // Portal-side output: resolve the SAME root FolderBuildHandoff serves downloads from, then the
            // per-request sub-folder ({BuildOutput}/{requestId}/), exactly like CompileStep's OutputRoot.
            var outputRoot = handoff.ResolveOutputPath(string.Empty);
            var targetDir = handoff.ResolveOutputPath(request.Id.ToString());
            Directory.CreateDirectory(targetDir);

            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            // Idempotency guard: existing recorded filenames for this request (skip re-inserts on a retry).
            var existing = await db.BuildArtifacts
                .Where(a => a.CoinRequestId == request.Id)
                .Select(a => a.FileName)
                .ToListAsync(ct);
            var existingSet = new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);

            var added = 0;
            foreach (var sourcePath in Directory.EnumerateFiles(artifactsDir, "*", SearchOption.TopDirectoryOnly))
            {
                var fileName = Path.GetFileName(sourcePath);

                // Skip the build engine's failure marker  -  it is not a deliverable.
                if (string.Equals(fileName, FolderBuildHandoff.FailureMarkerName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var destPath = Path.Combine(targetDir, fileName);
                // Always copy (overwrite) so the served file matches the agent's latest output, even on a
                // retry; the DB row is only ADDED when absent (idempotent).
                File.Copy(sourcePath, destPath, overwrite: true);

                if (existingSet.Contains(fileName))
                {
                    log.AppendLine($"Harvest: artifact row for {fileName} already recorded  -  file refreshed, row kept.");
                    continue;
                }

                var info = new FileInfo(destPath);
                db.BuildArtifacts.Add(new BuildArtifact
                {
                    CoinRequestId = request.Id,
                    FileName = fileName,
                    RelativePath = Path.GetRelativePath(outputRoot, destPath).Replace('\\', '/'),
                    SizeBytes = info.Length,
                    CreatedUtc = DateTime.UtcNow,
                    // Match the in-app CompileStep policy: Demo downloads expire after 90 days, paid never.
                    ExpiresUtc = request.Tier == CoinTier.Demo ? DateTime.UtcNow.AddDays(90) : null,
                });
                existingSet.Add(fileName);
                added++;
            }

            if (added > 0)
            {
                await db.SaveChangesAsync(ct);
            }

            log.AppendLine($"Harvest: recorded {added} wallet download(s) from {artifactsDir}.");
            logger.LogInformation("Harvested {Count} download(s) for request {RequestId} from {Dir}",
                added, request.Id, artifactsDir);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // The harvest IS the core  -  log it LOUDLY  -  but a harvest fault must never crash the dispatch
            // loop nor fail an otherwise-good build (Status still becomes Ready below).
            logger.LogError(ex, "Harvest of remote artifacts for request {RequestId} (job {JobId}) failed", request.Id, jobId);
            log.AppendLine($"Harvest: ERROR (downloads may be missing): {ex.Message}");
            notifications.OpsError(SlackChannelKind.Forge,
                $"Harvest of remote artifacts for req-{request.Id} (job {jobId}) failed", ex);
        }
    }

    /// <summary>
    /// Provision the customer's GitHub repo for a SUCCESSFUL REMOTE build. Because a remote agent builds
    /// on its own box, the portal never holds the build's source on disk, so the post-build
    /// <c>GitHubProvisionStep</c> can't run. We re-derive the source LOCALLY here (deterministic from the
    /// same recipe + base  -  the repo carries the coin's source, not the compiled wallets) and push it via
    /// the shared <see cref="GitHubProvisioner"/>, recording <c>RepoUrl</c> on the request + its order.
    /// Best-effort and idempotent: gated on GitHub enabled/configured + paid (unless IncludeDemo), skips
    /// an already-provisioned request, and never throws out of the dispatch (a repo failure must not fail
    /// an otherwise-good build). Mirrors <see cref="GitHubProvisionStep"/> + the CoinUpdateScheduler.
    /// </summary>
    private async Task ProvisionGitHubRepoAsync(
        IServiceScope scope, CoinRequest request, CoinRecipeForm form, StringBuilder log, CancellationToken ct)
    {
        try
        {
            var sp = scope.ServiceProvider;
            var gh = sp.GetRequiredService<IOptionsMonitor<GitHubOptions>>().CurrentValue;
            if (!gh.Enabled || !gh.IsConfigured)
            {
                log.AppendLine("GitHub: repo provisioning disabled/unconfigured  -  skipped.");
                return;
            }
            if (request.Tier == CoinTier.Demo && !gh.IncludeDemo)
            {
                log.AppendLine("GitHub: Demo build  -  repo provisioning skipped (GitHub:IncludeDemo=false).");
                return;
            }

            var db = sp.GetRequiredService<AppDbContext>();
            var fresh = await db.CoinRequests.FirstOrDefaultAsync(r => r.Id == request.Id, ct);
            if (fresh is null)
            {
                return;
            }
            if (!string.IsNullOrWhiteSpace(fresh.RepoUrl) && fresh.RepoAccessGranted)
            {
                log.AppendLine($"GitHub: already provisioned ({fresh.RepoUrl})  -  skipped.");
                return;
            }

            var order = await db.Orders
                .Where(o => o.CoinRequestId == fresh.Id)
                .OrderByDescending(o => o.CreatedUtc)
                .FirstOrDefaultAsync(ct);
            var orderNumber = string.IsNullOrWhiteSpace(order?.OrderNumber) ? $"REQ-{fresh.Id}" : order!.OrderNumber;
            var repoName = GitHubProvisionStep.BuildRepoName(orderNumber, fresh.Name, fresh.Id);
            var customerUser = GitHubProvisionStep.ResolveCustomerGitHubUser(fresh, order);

            var runner = sp.GetRequiredService<IGenerationRunner>();
            if (!runner.EngineAvailable)
            {
                log.AppendLine("GitHub: local generation engine unavailable  -  repo not provisioned this run.");
                return;
            }
            var baseTrees = sp.GetRequiredService<BaseTreeProvider>();
            var basePath = await baseTrees.EnsureBaseTreeAsync(form.CoinType.Base, log, ct);
            if (basePath is null)
            {
                log.AppendLine($"GitHub: base '{form.CoinType.Base}' unavailable locally  -  repo not provisioned this run.");
                return;
            }
            var assembler = sp.GetRequiredService<RecipeAssembler>();
            var recipeJson = assembler.BuildJson(form);

            var workTree = Path.Combine(engineOptions.CurrentValue.WorkDir, $"ghpub-{fresh.Id}-{Guid.NewGuid():N}");
            try
            {
                Directory.CreateDirectory(workTree);
                var gen = runner.Generate(recipeJson, basePath, workTree);
                log.Append(gen.Log);
                if (!gen.Success || gen.OutputDirectory is null)
                {
                    log.AppendLine("GitHub: local re-derive for publish failed  -  repo not provisioned this run.");
                    return;
                }

                var provisioner = sp.GetRequiredService<GitHubProvisioner>();
                var result = await provisioner.ProvisionAsync(repoName, gen.OutputDirectory, customerUser, log, ct);
                if (result.RepoUrl is null)
                {
                    return; // disabled / could-not-create  -  already logged by the provisioner
                }

                fresh.RepoUrl = result.RepoUrl;
                fresh.RepoAccessGranted = result.AccessGranted;
                if (order is not null)
                {
                    order.RepoUrl = result.RepoUrl;
                    order.RepoAccessGranted = result.AccessGranted;
                }
                await db.SaveChangesAsync(ct);
                logger.LogInformation("GitHub repo provisioned for remote build req {RequestId}: {RepoUrl} (access: {Granted})",
                    fresh.Id, result.RepoUrl, result.AccessGranted);
                notifications.EnqueueDiscord(fresh.Id, DiscordEvent.Delivered, result.AccessGranted
                    ? $" **{fresh.Name}** ({fresh.Ticker}) delivered  -  your private repo is ready: {result.RepoUrl}"
                    : $" **{fresh.Name}** ({fresh.Ticker}) delivered  -  repo: {result.RepoUrl}.");
            }
            finally
            {
                try { if (Directory.Exists(workTree)) Directory.Delete(workTree, recursive: true); }
                catch { /* best-effort scratch cleanup */ }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "GitHub provisioning for remote build req {RequestId} threw", request.Id);
            log.AppendLine($"GitHub: provisioning error (non-fatal): {ex.Message}");
        }
    }

    // Cap stored build logs generously  -  60k was far too small for a full `depends` compile and, worse,
    // it kept the HEAD and cut the TAIL, dropping the terminal error (the one line you actually need). Keep
    // BOTH the head (recipe/setup) and the tail (the failure) so a long log is still useful end-to-end.
    private static string Truncate(string s, int max = 4_000_000)
    {
        if (s.Length <= max) return s;
        var head = max * 2 / 5;
        return s[..head] + $"\n...(truncated {s.Length - max:N0} chars)...\n" + s[^(max - head)..];
    }
#endif

    /// <summary>
    /// Reconciler: periodically recompute each server's <see cref="RemoteServer.InFlight"/> from the
    /// CoinRequests currently in a non-terminal Building state assigned to it, healing drift after a crash
    /// (e.g. a request reclaimed back to Queued, or terminated without the decrement landing).
    /// </summary>
    private async Task ReconcileAsync(CancellationToken ct)
    {
        // Run at most once a minute  -  it's a self-healing sweep, not a hot path.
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
        // Queued assignments too  -  but exclude internal slots already released by the BuildWorker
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
                logger.LogWarning("Reconciling server #{ServerId} InFlight {Was} -> {Now}", s.Id, s.InFlight, truth);
                await servers.SetInFlightAsync(s.Id, truth, ct);
            }
        }
    }
}
